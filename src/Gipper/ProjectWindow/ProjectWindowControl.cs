using System;
using System.Collections.Generic;
using System.Linq;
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

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// The Project Window's content: a filter box over a list of matching files. The filter box always keeps the
	/// keyboard; keys that navigate (arrows, PgUp/PgDn, Ctrl+Home/End) move the list's selection instead.
	/// </summary>
	internal sealed class ProjectWindowControl : DockPanel
	{
		#region fields
		// Refreshing on every activation would be wasteful; events keep the list current, this is a safety net.
		private static readonly TimeSpan ActivationRefreshInterval = TimeSpan.FromSeconds(30);

		private readonly SolutionFileIndex _index;
		private readonly TextBox _filter;
		private readonly ListBox _list;
		private readonly TextBlock _status;
		private DateTime _lastActivationRefresh = DateTime.MinValue;
		#endregion

		#region constructors
		public ProjectWindowControl(SolutionFileIndex index)
		{
			_index = index;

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

			_list = new ListBox
			{
				Focusable = false,
				BorderThickness = new Thickness(0),
				Background = Brushes.Transparent,
				HorizontalContentAlignment = HorizontalAlignment.Stretch,
				ItemContainerStyle = CreateItemStyle(),
				ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(MatchRow)) },
			};
			_list.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
			ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
			VirtualizingPanel.SetIsVirtualizing(_list, true);
			VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
			_list.PreviewMouseLeftButtonUp += (sender, e) => FocusFilter();
			_list.MouseDoubleClick += (sender, e) => OpenSelected(stayHere: false);
			Children.Add(_list);

			// Wherever focus lands in the window (a click, Visual Studio activating it), send it to the filter.
			IsKeyboardFocusWithinChanged += (sender, e) =>
			{
				if((bool) e.NewValue)
					OnActivated();
				else
					StartOver(); // each visit starts a new search, as in Source Insight
			};
			GotKeyboardFocus += (sender, e) =>
			{
				if(!ReferenceEquals(e.NewFocus, _filter))
					FocusFilter();
			};
			Focusable = true;

			_index.FilesChanged += (sender, e) => ApplyFilter(keepSelection: true);
			ApplyFilter(keepSelection: false);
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
				Select(_list.Items.Count == 0 ? -1 : 0);
		}

		private void OnActivated()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(DateTime.UtcNow - _lastActivationRefresh > ActivationRefreshInterval)
			{
				_lastActivationRefresh = DateTime.UtcNow;
				_index.RequestRefresh(TimeSpan.Zero);
			}
		}

		private void FocusFilter()
		{
			_filter.Focus();
			Keyboard.Focus(_filter);
		}

		private void ApplyFilter(bool keepSelection)
		{
			string selectedPath = keepSelection ? (_list.SelectedItem as FileMatch)?.File.FullPath : null;

			IReadOnlyList<FileMatch> matches = FileMatcher.Match(_filter.Text, _index.Files);
			_list.ItemsSource = matches;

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
			Select(matches.Count == 0 ? -1 : selectedIndex);

			_status.Text = _index.Files.Count == 0
				? "No solution files"
				: matches.Count == _index.Files.Count
					? $"{matches.Count:N0} files"
					: $"{matches.Count:N0} of {_index.Files.Count:N0} files";
		}

		private void Select(int index)
		{
			_list.SelectedIndex = index;
			if(index >= 0)
				_list.ScrollIntoView(_list.Items[index]);
		}

		private void MoveSelection(int delta)
		{
			int count = _list.Items.Count;
			if(count == 0)
				return;

			int index = _list.SelectedIndex < 0 ? 0 : _list.SelectedIndex + delta;
			Select(Math.Max(0, Math.Min(count - 1, index)));
		}

		private int PageSize()
		{
			// Rows visible in the list; any realized row gives the height.
			var container = _list.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, _list.SelectedIndex)) as FrameworkElement;
			double rowHeight = container != null && container.ActualHeight > 0 ? container.ActualHeight : 18;
			return Math.Max(1, (int) (_list.ActualHeight / rowHeight) - 1);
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
					MoveSelection(-PageSize());
					break;
				case Key.PageDown:
					MoveSelection(PageSize());
					break;
				case Key.Home when ctrl:
					Select(_list.Items.Count == 0 ? -1 : 0);
					break;
				case Key.End when ctrl:
					Select(_list.Items.Count - 1);
					break;
				case Key.Enter:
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
			if(!(_list.SelectedItem is FileMatch match))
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

		private static Style CreateItemStyle()
		{
			var border = new FrameworkElementFactory(typeof(Border), "Bd");
			border.SetValue(Border.PaddingProperty, new Thickness(6, 1, 6, 1));
			border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
			border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));

			var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = border };
			var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
			selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(TreeViewColors.SelectedItemActiveBrushKey), "Bd"));
			selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(TreeViewColors.SelectedItemActiveTextBrushKey)));
			template.Triggers.Add(selected);

			var style = new Style(typeof(ListBoxItem));
			style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
			style.Setters.Add(new Setter(Control.TemplateProperty, template));
			return style;
		}
		#endregion

		#region nested types
		/// <summary>One row: the file name with matched characters in bold, then its directory, dimmed.</summary>
		private sealed class MatchRow : TextBlock
		{
			public MatchRow()
			{
				TextTrimming = TextTrimming.CharacterEllipsis;
				DataContextChanged += (sender, e) => Build(e.NewValue as FileMatch);
			}

			private void Build(FileMatch match)
			{
				Inlines.Clear();
				if(match == null)
					return;

				AddHighlighted(Inlines, match.File.FileName, match.FileNameHighlights, dim: false);
				if(match.File.Directory.Length > 0)
				{
					Inlines.Add(new Run("   "));
					AddHighlighted(Inlines, match.File.Directory, match.DirectoryHighlights, dim: true);
				}
				ToolTip = match.File.FullPath;
			}

			private static void AddHighlighted(InlineCollection inlines, string text, IReadOnlyList<int> highlights, bool dim)
			{
				var marked = new HashSet<int>(highlights);
				int start = 0;
				while(start < text.Length)
				{
					bool bold = marked.Contains(start);
					int end = start + 1;
					while(end < text.Length && marked.Contains(end) == bold)
						++end;

					var run = new Run(text.Substring(start, end - start));
					if(bold)
						run.FontWeight = FontWeights.Bold;
					if(dim)
						run.Foreground = DimBrush;
					inlines.Add(run);
					start = end;
				}
			}

			// A mid gray reads on both light and dark themes, and on the selection highlight.
			private static readonly Brush DimBrush = CreateDimBrush();

			private static Brush CreateDimBrush()
			{
				var brush = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));
				brush.Freeze();
				return brush;
			}
		}
		#endregion
	}
}
