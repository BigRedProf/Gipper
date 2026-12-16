using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using Microsoft.VisualStudio.PlatformUI;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// A list of file matches that draws only the rows in view, from a fixed pool of row elements. Showing a new
	/// result (every keystroke) rewrites the text of those few rows and nothing else, whatever the number of
	/// matches; a <see cref="ListBox"/> instead rebuilt every visible row container, which cost about 100 ms.
	/// Never takes the keyboard: the Project Window's filter box drives it.
	/// </summary>
	internal sealed class FileListView : Grid
	{
		#region fields
		private readonly Canvas _rowHost;
		private readonly ScrollBar _scrollBar;
		private readonly List<Row> _rows = new List<Row>();
		private IReadOnlyList<FileMatch> _items = new FileMatch[0];
		private int _selectedIndex = -1;
		private int _topIndex;
		private double _rowHeight;
		#endregion

		#region constructors
		static FileListView()
		{
			// A new font means a new row height.
			TextElement.FontSizeProperty.OverrideMetadata(typeof(FileListView),
				new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));
			TextElement.FontFamilyProperty.OverrideMetadata(typeof(FileListView),
				new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));
		}

		public FileListView()
		{
			ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			Background = Brushes.Transparent; // so the whole area takes the mouse
			Focusable = false;

			_rowHost = new Canvas { ClipToBounds = true };
			SetColumn(_rowHost, 0);
			Children.Add(_rowHost);

			_scrollBar = new ScrollBar { Orientation = Orientation.Vertical, Minimum = 0, SmallChange = 1, Focusable = false };
			_scrollBar.Scroll += (sender, e) => SetTopIndex((int) Math.Round(_scrollBar.Value));
			SetColumn(_scrollBar, 1);
			Children.Add(_scrollBar);

			_rowHost.SizeChanged += (sender, e) => Relayout();
			PreviewMouseWheel += OnMouseWheel;
			MouseLeftButtonDown += OnMouseLeftButtonDown;
		}
		#endregion

		#region events
		/// <summary>Raised when a row is double-clicked.</summary>
		public event EventHandler ItemActivated;
		#endregion

		#region properties
		public IReadOnlyList<FileMatch> Items
		{
			get => _items;
			set
			{
				_items = value ?? new FileMatch[0];
				_selectedIndex = Math.Min(_selectedIndex, _items.Count - 1);
				_topIndex = 0;
				UpdateScrollBar();
				Render();
			}
		}

		public int Count => _items.Count;

		public int SelectedIndex
		{
			get => _selectedIndex;
			set
			{
				_selectedIndex = _items.Count == 0 ? -1 : Math.Max(0, Math.Min(_items.Count - 1, value));
				EnsureVisible(_selectedIndex);
				Render();
			}
		}

		public FileMatch SelectedItem => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

		/// <summary>Rows that fit entirely in view: the distance PgUp and PgDn move.</summary>
		public int PageSize => _rowHeight > 0 ? Math.Max(1, (int) (_rowHost.ActualHeight / _rowHeight)) : 1;
		#endregion

		#region private methods
		private static void OnFontChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
		{
			var view = (FileListView) d;
			if(view.IsLoaded)
				view.Relayout();
		}

		/// <summary>Creates enough rows to fill the height, after a size or font change.</summary>
		private void Relayout()
		{
			if(_rows.Count == 0)
				AddRow();

			_rowHeight = Math.Max(1, _rows[0].MeasureHeight());

			int needed = (int) Math.Ceiling(_rowHost.ActualHeight / _rowHeight) + 1;
			while(_rows.Count < needed)
				AddRow();
			for(int i = 0; i < _rows.Count; ++i)
			{
				Canvas.SetTop(_rows[i], i * _rowHeight);
				_rows[i].Width = _rowHost.ActualWidth;
				_rows[i].Height = _rowHeight;
				_rows[i].Reset();
			}

			EnsureVisible(_selectedIndex);
			UpdateScrollBar();
			Render();
		}

		private void AddRow()
		{
			var row = new Row();
			_rowHost.Children.Add(row);
			_rows.Add(row);
		}

		private void UpdateScrollBar()
		{
			int page = PageSize;
			int maximum = Math.Max(0, _items.Count - page);
			_scrollBar.Maximum = maximum;
			_scrollBar.ViewportSize = page;
			_scrollBar.LargeChange = page;
			_scrollBar.Value = Math.Min(_topIndex, maximum);
			_scrollBar.Visibility = maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
		}

		private void EnsureVisible(int index)
		{
			if(index < 0)
				return;
			if(index < _topIndex)
				_topIndex = index;
			else if(index >= _topIndex + PageSize)
				_topIndex = index - PageSize + 1;
			_scrollBar.Value = _topIndex;
		}

		private void SetTopIndex(int topIndex)
		{
			_topIndex = Math.Max(0, Math.Min(Math.Max(0, _items.Count - PageSize), topIndex));
			_scrollBar.Value = _topIndex;
			Render();
		}

		private void Render()
		{
			for(int i = 0; i < _rows.Count; ++i)
			{
				int index = _topIndex + i;
				FileMatch match = index < _items.Count ? _items[index] : null;
				_rows[i].Show(match, selected: match != null && index == _selectedIndex);
			}
		}

		private int RowIndexAt(Point point)
		{
			int index = _rowHeight > 0 ? _topIndex + (int) (point.Y / _rowHeight) : -1;
			return index >= 0 && index < _items.Count ? index : -1;
		}

		private void OnMouseWheel(object sender, MouseWheelEventArgs e)
		{
			SetTopIndex(_topIndex - Math.Sign(e.Delta) * SystemParameters.WheelScrollLines);
			e.Handled = true;
		}

		private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
		{
			if(e.OriginalSource is DependencyObject source && IsWithin(source, _scrollBar))
				return;

			int index = RowIndexAt(e.GetPosition(_rowHost));
			if(index < 0)
				return;

			SelectedIndex = index;
			if(e.ClickCount == 2)
				ItemActivated?.Invoke(this, EventArgs.Empty);
		}

		private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
		{
			for(DependencyObject current = element; current != null; current = VisualTreeHelper.GetParent(current))
			{
				if(ReferenceEquals(current, ancestor))
					return true;
			}
			return false;
		}
		#endregion

		#region nested types
		/// <summary>
		/// One row, reused for whichever match scrolls into it, drawn directly with <see cref="FormattedText"/>
		/// (cheaper than a TextBlock of runs): the file name with matched characters in bold, then its directory,
		/// dimmed. Font and text color are inherited from the window.
		/// </summary>
		private sealed class Row : FrameworkElement
		{
			private const double HorizontalPadding = 6;
			private const double VerticalPadding = 1;
			private const string Separator = "   ";

			// A mid gray reads on both light and dark themes, and on the selection highlight.
			private static readonly Brush DimBrush = CreateDimBrush();

			private FileMatch _match;
			private bool _selected;

			static Row()
			{
				// The text color follows the theme, inherited from the window; redraw when it changes.
				TextElement.ForegroundProperty.OverrideMetadata(typeof(Row),
					new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
			}

			public FileMatch Shown => _match;

			public void Show(FileMatch match, bool selected)
			{
				if(ReferenceEquals(match, _match) && selected == _selected)
					return;

				_match = match;
				_selected = selected;
				ToolTip = match?.File.FullPath;
				InvalidateVisual();
			}

			/// <summary>Forgets what is shown, so the next <see cref="Show"/> redraws.</summary>
			public void Reset()
			{
				_match = null;
				InvalidateVisual();
			}

			/// <summary>The height a row needs in the current font.</summary>
			public double MeasureHeight()
			{
				return CreateText("Wg", TextElement.GetForeground(this)).Height + 2 * VerticalPadding;
			}

			protected override void OnRender(DrawingContext drawingContext)
			{
				if(_match == null)
					return;

				Brush foreground = TextElement.GetForeground(this);
				if(_selected)
				{
					var background = TryFindResource(TreeViewColors.SelectedItemActiveBrushKey) as Brush;
					foreground = TryFindResource(TreeViewColors.SelectedItemActiveTextBrushKey) as Brush ?? foreground;
					drawingContext.DrawRectangle(background, null, new Rect(RenderSize));
				}

				SolutionFile file = _match.File;
				string text = file.Directory.Length > 0 ? file.FileName + Separator + file.Directory : file.FileName;
				FormattedText formatted = CreateText(text, foreground);
				formatted.MaxTextWidth = Math.Max(1, RenderSize.Width - 2 * HorizontalPadding);
				formatted.MaxLineCount = 1;
				formatted.Trimming = TextTrimming.CharacterEllipsis;

				foreach(int position in _match.FileNameHighlights)
					formatted.SetFontWeight(FontWeights.Bold, position, 1);
				if(file.Directory.Length > 0)
				{
					int directoryStart = file.FileName.Length + Separator.Length;
					formatted.SetForegroundBrush(DimBrush, directoryStart, file.Directory.Length);
					foreach(int position in _match.DirectoryHighlights)
						formatted.SetFontWeight(FontWeights.Bold, directoryStart + position, 1);
				}

				drawingContext.DrawText(formatted, new Point(HorizontalPadding, VerticalPadding));
			}

			private FormattedText CreateText(string text, Brush foreground)
			{
				var typeface = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
				return new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
					typeface, TextElement.GetFontSize(this), foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
			}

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
