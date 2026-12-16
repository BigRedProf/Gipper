using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// The Project Window's content: a filter box over a list of matching files. The filter box always keeps the
	/// keyboard; keys that navigate (arrows, PgUp/PgDn, Ctrl+Home/End) move the list's selection instead.
	/// </summary>
	internal sealed class ProjectWindowControl : DockPanel
	{
		#region fields
		private readonly SolutionFileIndex _index;
		private readonly JoinableTaskFactory _joinableTaskFactory;
		private readonly TextBox _filter;
		private readonly FileListView _list;
		private readonly TextBlock _status;

		// What the list shows: the files and query it was computed from, and the result.
		private IReadOnlyList<SolutionFile> _shownFiles;
		private string _shownQuery = string.Empty;
		private IReadOnlyList<FileMatch> _shownMatches = new FileMatch[0];

		private string _lastFilterTiming;

		// Incremented per filter request, so only the latest background result is shown.
		private int _filterVersion;
		#endregion

		#region constructors
		public ProjectWindowControl(SolutionFileIndex index, JoinableTaskFactory joinableTaskFactory)
		{
			_index = index;
			_joinableTaskFactory = joinableTaskFactory;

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
			_filter.TextChanged += (sender, e) => ApplyFilter(keepSelection: false);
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

			_list = new FileListView();
			_list.PreviewMouseLeftButtonUp += (sender, e) => FocusFilter();
			_list.ItemActivated += (sender, e) => OpenSelected(stayHere: false);
			Children.Add(_list);

			// Wherever focus lands in the window (a click, Visual Studio activating it), send it to the filter.
			IsKeyboardFocusWithinChanged += (sender, e) =>
			{
				if(!(bool) e.NewValue)
					StartOver(); // each visit starts a new search, as in Source Insight
			};
			GotKeyboardFocus += (sender, e) =>
			{
				if(!ReferenceEquals(e.NewFocus, _filter))
					FocusFilter();
			};
			Focusable = true;

			_index.FilesChanged += (sender, e) => ApplyFilter(keepSelection: true);
			_index.IsListingChanged += (sender, e) => UpdateStatus();
			ApplyFilterNow(keepSelection: false);
		}
		#endregion

		#region methods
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
				_filter.Clear(); // TextChanged reapplies the filter and selects the first file
			else
				Select(0);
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
			IReadOnlyList<SolutionFile> files = _index.Files;
			IEnumerable<SolutionFile> candidates = GetCandidates(query, files);
			int version = ++_filterVersion;

			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				var stopwatch = System.Diagnostics.Stopwatch.StartNew();
				await TaskScheduler.Default;
				IReadOnlyList<FileMatch> matches = FileMatcher.Match(query, candidates);
				TimeSpan matchTime = stopwatch.Elapsed;
				await _joinableTaskFactory.SwitchToMainThreadAsync();
				if(version == _filterVersion)
				{
					Show(query, files, matches, keepSelection);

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
			IReadOnlyList<SolutionFile> files = _index.Files;
			++_filterVersion; // supersedes any background result still on its way
			Show(query, files, FileMatcher.Match(query, GetCandidates(query, files)), keepSelection);
		}

		private bool IsShowing(string query) => query == _shownQuery && ReferenceEquals(_index.Files, _shownFiles);

		/// <summary>
		/// The files worth matching against <paramref name="query"/>. When it only adds to the query on show (and
		/// adds no path separator, which widens a term to directories), every match is among the shown matches.
		/// </summary>
		private IEnumerable<SolutionFile> GetCandidates(string query, IReadOnlyList<SolutionFile> files)
		{
			if(ReferenceEquals(files, _shownFiles) && _shownQuery.Length > 0
				&& query.StartsWith(_shownQuery, StringComparison.Ordinal)
				&& query.IndexOfAny(new[] { '/', '\\' }, _shownQuery.Length) < 0)
			{
				return _shownMatches.Select(match => match.File).ToArray();
			}
			return files;
		}

		private void Show(string query, IReadOnlyList<SolutionFile> files, IReadOnlyList<FileMatch> matches, bool keepSelection)
		{
			string selectedPath = keepSelection ? (_list.SelectedItem as FileMatch)?.File.FullPath : null;

			_shownQuery = query;
			_shownFiles = files;
			_shownMatches = matches;
			_list.Items = matches;

			int selectedIndex = 0;
			if(selectedPath != null)
			{
				for(int i = 0; i < matches.Count; ++i)
				{
					if(string.Equals(matches[i].File.FullPath, selectedPath, StringComparison.OrdinalIgnoreCase))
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
			int total = _shownFiles?.Count ?? 0;
			int shown = _shownMatches.Count;
			string text = total == 0
				? (_index.IsListing ? "Listing files…" : "No files")
				: shown == total ? $"{total:N0} files" : $"{shown:N0} of {total:N0} files";
			if(total > 0 && _index.IsListing)
				text += " (updating…)";

			_status.Text = text;
			string listing = _index.LastFullListingTime > TimeSpan.Zero
				? $"last full listing took {_index.LastFullListingTime.TotalSeconds:N1} s"
				: null;
			string timing = string.Join("; ", new[] { listing, _lastFilterTiming }.Where(t => t != null));
			_status.ToolTip = timing.Length > 0 ? char.ToUpperInvariant(timing[0]) + timing.Substring(1) : null;
		}

		private void Select(int index)
		{
			_list.SelectedIndex = index; // clamped to the list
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
					if(_filter.Text.Length > 0)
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
			FileMatch match = _list.SelectedItem;
			if(match == null)
				return;

			try
			{
				VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, match.File.FullPath, Guid.Empty,
					out _, out _, out IVsWindowFrame documentFrame);
				if(documentFrame == null)
					return;

				if(stayHere)
				{
					documentFrame.ShowNoActivate();
					FocusFilter();
				}
				else
				{
					ErrorHandler.ThrowOnFailure(documentFrame.Show());
				}
			}
			catch(Exception ex)
			{
				_status.Text = $"Could not open {match.File.FileName}: {ex.Message}";
			}
		}

		private void ReturnToEditor()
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
