using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;

namespace Gipper.FilterWindow
{
	/// <summary>
	/// A keyboard-first filter window's content: a filter box over a list of matches, after Source Insight. The filter
	/// box always keeps the keyboard; keys that navigate (arrows, PgUp/PgDn, Ctrl+Home/End) move the list's selection
	/// instead. What is listed, and what opening an entry means, come from an <see cref="IFilterModel"/>.
	/// </summary>
	/// <remarks>
	/// Docked (the Project Window, File Symbols), the filter clears when the window loses focus. As a popup (Universal Symbols),
	/// the window also hides itself then, and after opening an entry or Esc.
	/// </remarks>
	internal sealed class FilterWindowControl : DockPanel
	{
		#region fields
		private readonly IFilterModel _model;
		private readonly JoinableTaskFactory _joinableTaskFactory;
		private readonly Func<IVsWindowFrame> _getFrame;
		private readonly bool _isPopup;
		private readonly TextBox _filter;
		private readonly FilterListView _list;
		private readonly TextBlock _status;

		// What the list shows: the snapshot and query it was computed from, and the result.
		private object _shownSnapshot;
		private string _shownQuery = string.Empty;
		private IReadOnlyList<IListEntry> _shownMatches = new IListEntry[0];
		private string _lastFilterTiming;
		private string _message;

		// Opening an entry and staying here moves focus to the editor and back; that is not leaving.
		private DateTime _ignoreLeavingUntil;

		// Incremented per filter request, so only the latest background result is shown.
		private int _filterVersion;
		#endregion

		#region constructors
		public FilterWindowControl(IFilterModel model, JoinableTaskFactory joinableTaskFactory, Func<IVsWindowFrame> getFrame, bool isPopup)
		{
			_model = model;
			_joinableTaskFactory = joinableTaskFactory;
			_getFrame = getFrame;
			_isPopup = isPopup;

			SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
			SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
			SetResourceReference(TextElement.FontFamilyProperty, VsFonts.EnvironmentFontFamilyKey);
			SetResourceReference(TextElement.FontSizeProperty, VsFonts.EnvironmentFontSizeKey);
			LastChildFill = true;

			_filter = new TextBox
			{
				Margin = new Thickness(4),
				Padding = new Thickness(2),
				BorderThickness = new Thickness(1),
			};
			_filter.SetResourceReference(Control.BackgroundProperty, CommonControlsColors.TextBoxBackgroundBrushKey);
			_filter.SetResourceReference(Control.ForegroundProperty, CommonControlsColors.TextBoxTextBrushKey);
			_filter.SetResourceReference(Control.BorderBrushProperty, CommonControlsColors.TextBoxBorderFocusedBrushKey);
			_filter.SetResourceReference(TextBoxBase.CaretBrushProperty, CommonControlsColors.TextBoxTextBrushKey);
			_filter.SetResourceReference(TextBoxBase.SelectionBrushProperty, EnvironmentColors.SystemHighlightBrushKey);
			_filter.TextChanged += (sender, e) =>
			{
				_message = null;
				ApplyFilter(keepSelection: false);
				_model.OnQueryChanged(_filter.Text);
			};
			_filter.PreviewKeyDown += Filter_PreviewKeyDown;
			SetDock(_filter, Dock.Top);
			Children.Add(_filter);

			_status = new TextBlock
			{
				Margin = new Thickness(6, 2, 6, 4),
				Opacity = 0.7,
			};
			SetDock(_status, Dock.Bottom);
			Children.Add(_status);

			_list = new FilterListView();
			_list.PreviewMouseLeftButtonUp += (sender, e) => FocusFilter();
			_list.ItemActivated += (sender, e) => OpenSelected(stayHere: false);
			Children.Add(_list);

			// Wherever focus lands in the window (a click, Visual Studio activating it), send it to the filter.
			IsKeyboardFocusWithinChanged += (sender, e) =>
			{
				if(!(bool) e.NewValue)
					OnLeft();
			};
			GotKeyboardFocus += (sender, e) =>
			{
				if(!ReferenceEquals(e.NewFocus, _filter))
					FocusFilter();
			};
			Focusable = true;

			_model.SnapshotChanged += (sender, e) => ApplyFilter(keepSelection: true);
			_model.IsListingChanged += (sender, e) => UpdateStatus();
			_model.CurrentKeyChanged += (sender, e) =>
			{
				if(_filter.Text.Length == 0 && _shownQuery.Length == 0)
					SelectKey(_model.CurrentKey);
			};
			ApplyFilterNow(keepSelection: false);
		}
		#endregion

		#region methods
		/// <summary>Clears the filter and puts the keyboard in it, ready for a new search.</summary>
		public void StartNewSearch()
		{
			StartOver();
			FocusFilter();
		}
		#endregion

		#region private methods
		private void StartOver()
		{
			if(_filter.Text.Length > 0)
				_filter.Clear(); // TextChanged reapplies the filter and selects the first (or current) entry
			else if(!SelectKey(_model.CurrentKey))
				Select(0);
		}

		/// <summary>Selects the shown entry with this key, if there is one.</summary>
		private bool SelectKey(string key)
		{
			if(key == null)
				return false;
			for(int i = 0; i < _shownMatches.Count; ++i)
			{
				if(string.Equals(_model.GetKey(_shownMatches[i]), key, StringComparison.Ordinal))
				{
					Select(i);
					return true;
				}
			}
			return false;
		}

		private void OnLeft()
		{
			if(DateTime.UtcNow < _ignoreLeavingUntil)
				return;

			StartOver(); // each visit starts a new search, as in Source Insight
			if(_isPopup)
				Hide();
		}

		private void Hide()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_getFrame()?.Hide();
		}

		private void FocusFilter()
		{
			_filter.Focus();
			Keyboard.Focus(_filter);
		}

		/// <summary>
		/// Filters on a background thread and shows the result when it is still the latest, so typing never waits for
		/// matching. Typing more characters refines the shown matches instead of starting over.
		/// </summary>
		private void ApplyFilter(bool keepSelection)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			string query = _filter.Text;
			object snapshot = _model.Snapshot;
			IReadOnlyList<IListEntry> refineFrom = GetRefineFrom(query, snapshot);
			int version = ++_filterVersion;

			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				var stopwatch = System.Diagnostics.Stopwatch.StartNew();
				await TaskScheduler.Default;
				IReadOnlyList<IListEntry> matches = _model.Match(query, snapshot, refineFrom);
				TimeSpan matchTime = stopwatch.Elapsed;
				await _joinableTaskFactory.SwitchToMainThreadAsync();
				if(version == _filterVersion)
				{
					Show(query, snapshot, matches, keepSelection);

					// Idle priority runs after layout and rendering: the time until the result is on screen.
					await _joinableTaskFactory.WithPriority(VsTaskRunContext.UIThreadIdlePriority).SwitchToMainThreadAsync(alwaysYield: true);
					_lastFilterTiming = $"last filter: matched in {matchTime.TotalMilliseconds:N0} ms, on screen in {stopwatch.Elapsed.TotalMilliseconds:N0} ms";
					UpdateStatus();
				}
			});
		}

		/// <summary>Filters right away, on the UI thread: for when the result is needed now.</summary>
		private void ApplyFilterNow(bool keepSelection)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			string query = _filter.Text;
			object snapshot = _model.Snapshot;
			++_filterVersion; // supersedes any background result still on its way
			Show(query, snapshot, _model.Match(query, snapshot, GetRefineFrom(query, snapshot)), keepSelection);
		}

		private bool IsShowing(string query) => query == _shownQuery && ReferenceEquals(_model.Snapshot, _shownSnapshot);

		/// <summary>The shown matches, when every match of <paramref name="query"/> is among them; otherwise null.</summary>
		private IReadOnlyList<IListEntry> GetRefineFrom(string query, object snapshot)
		{
			return ReferenceEquals(snapshot, _shownSnapshot) && _shownQuery.Length > 0 && _model.CanRefine(_shownQuery, query)
				? _shownMatches
				: null;
		}

		private void Show(string query, object snapshot, IReadOnlyList<IListEntry> matches, bool keepSelection)
		{
			// Unfiltered, the entry that follows the editor wins; otherwise keep the selection or take the best match.
			string selectedKey = query.Length == 0 && _model.CurrentKey != null ? _model.CurrentKey
				: keepSelection && _list.SelectedItem != null ? _model.GetKey(_list.SelectedItem)
				: null;

			_shownQuery = query;
			_shownSnapshot = snapshot;
			_shownMatches = matches;
			_list.Items = matches;

			int selectedIndex = 0;
			if(selectedKey != null)
			{
				for(int i = 0; i < matches.Count; ++i)
				{
					if(string.Equals(_model.GetKey(matches[i]), selectedKey, StringComparison.Ordinal))
					{
						selectedIndex = i;
						break;
					}
				}
			}
			Select(selectedIndex);
			UpdateStatus();
		}

		private void UpdateStatus()
		{
			string noun = _model.ItemNoun;
			int total = _model.Count;
			int shown = _shownMatches.Count;
			string text = total == 0
				? (_model.IsListing ? $"Listing {noun}…" : $"No {noun}")
				: shown == total && _shownQuery.Length == 0 ? $"{total:N0} {noun}" : $"{shown:N0} of {total:N0} {noun}";
			if(total > 0 && _model.IsListing)
				text += " (updating…)";

			_status.Text = _message ?? text;
			string timing = string.Join("; ", new[] { _model.StatusDetail, _lastFilterTiming }.Where(t => t != null));
			_status.ToolTip = timing.Length > 0 ? char.ToUpperInvariant(timing[0]) + timing.Substring(1) : null;
		}

		private void Select(int index)
		{
			_list.SelectedIndex = index; // clamped to the list

			// The rows are drawn, not controls, so tell screen readers (and UI tests) what is selected.
			IListEntry selected = _list.SelectedItem;
			System.Windows.Automation.AutomationProperties.SetHelpText(_filter,
				selected == null ? string.Empty : "Selected: " + selected.Name + (string.IsNullOrEmpty(selected.Detail) ? string.Empty : " " + selected.Detail));
		}

		private void MoveSelection(int delta)
		{
			Select(_list.SelectedIndex < 0 ? 0 : _list.SelectedIndex + delta);
		}

		private void Filter_PreviewKeyDown(object sender, KeyEventArgs e)
		{
			bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
			switch(e.Key)
			{
				case Key.Up:
					MoveSelection(-1);
					break;
				case Key.Down:
					MoveSelection(1);
					break;
				case Key.PageUp:
					MoveSelection(-_list.PageSize);
					break;
				case Key.PageDown:
					MoveSelection(_list.PageSize);
					break;
				case Key.Home when ctrl:
					Select(0);
					break;
				case Key.End when ctrl:
					Select(_list.Count - 1);
					break;
				case Key.Enter:
					if(!IsShowing(_filter.Text))
						ApplyFilterNow(keepSelection: false); // open what was typed, not what was shown a moment ago
					OpenSelected(stayHere: ctrl);
					break;
				case Key.Escape:
					if(_isPopup)
					{
						Hide();
						ReturnToEditor();
					}
					else if(_filter.Text.Length > 0)
						_filter.Clear();
					else
						ReturnToEditor();
					break;
				default:
					return;
			}
			e.Handled = true;
		}

		private void OpenSelected(bool stayHere)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			IListEntry entry = _list.SelectedItem;
			if(entry == null)
				return;

			if(stayHere)
				_ignoreLeavingUntil = DateTime.UtcNow.AddSeconds(1);
			string error = _model.Open(entry, stayHere);
			if(error != null)
			{
				_message = error;
				UpdateStatus();
				return;
			}

			if(stayHere)
			{
				// Opening may have activated the editor; once it has settled, bring this window back.
				_ = _joinableTaskFactory.RunAsync(async () =>
				{
					await _joinableTaskFactory.WithPriority(VsTaskRunContext.UIThreadBackgroundPriority).SwitchToMainThreadAsync(alwaysYield: true);
					_getFrame()?.Show();
					FocusFilter();
				});
			}
			else if(_isPopup)
			{
				Hide();
			}
		}

		private static void ReturnToEditor()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			var selection = Package.GetGlobalService(typeof(SVsShellMonitorSelection)) as IVsMonitorSelection;
			if(selection != null
				&& ErrorHandler.Succeeded(selection.GetCurrentElementValue((uint) VSConstants.VSSELELEMID.SEID_DocumentFrame, out object value))
				&& value is IVsWindowFrame documentFrame)
			{
				documentFrame.Show();
			}
		}
		#endregion
	}
}
