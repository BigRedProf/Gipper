using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

using Gipper.FilterWindow;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Threading;

using Task = System.Threading.Tasks.Task;

namespace Gipper.FileSymbols
{
	/// <summary>
	/// File Symbols' list: the types and members of the file in the active editor, from Roslyn, kept current as the
	/// file is edited. Follows the editor: <see cref="CurrentKey"/> is the member the caret is in (or, when the caret
	/// is scrolled out of view, the member in the middle of the view).
	/// </summary>
	internal sealed class FileSymbolsModel : IFilterModel, IDisposable
	{
		#region fields
		// Typing pauses this long before the file's symbols are listed again.
		private static readonly TimeSpan RebuildDelay = TimeSpan.FromMilliseconds(300);

		private readonly JoinableTaskFactory _joinableTaskFactory;
		private readonly JoinableTaskFactory _backgroundPriorityFactory;
		private readonly Dictionary<string, ImageSource> _icons = new Dictionary<string, ImageSource>(StringComparer.Ordinal);

		private IWpfTextView _view;
		private FileOutline _outline = FileOutline.Empty;
		private string _currentKey;
		private bool _isListing;
		private string _statusDetail;
		private CancellationTokenSource _buildCancellation;
		private bool _isDisposed;
		#endregion

		#region constructors
		public FileSymbolsModel(JoinableTaskFactory joinableTaskFactory)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_joinableTaskFactory = joinableTaskFactory;
			_backgroundPriorityFactory = joinableTaskFactory.WithPriority(VsTaskRunContext.UIThreadBackgroundPriority);

			if(ActiveViewTracker.ActiveView == null)
				ActiveViewTracker.SetActiveView(FindActiveView());
			ActiveViewTracker.ActiveViewChanged += OnActiveViewChanged;
			SetView(ActiveViewTracker.ActiveView);
		}
		#endregion

		#region IFilterModel
		public object Snapshot => _outline;
		public int Count => _outline.Symbols.Count;
		public event EventHandler SnapshotChanged;
		public bool IsListing => _isListing;
		public event EventHandler IsListingChanged;
		public string ItemNoun => _outline.FileName != null ? "symbols in " + _outline.FileName : "symbols";
		public string StatusDetail => _statusDetail;
		public string CurrentKey => _currentKey;
		public event EventHandler CurrentKeyChanged;

		public IReadOnlyList<IListEntry> Match(string query, object snapshot, IReadOnlyList<IListEntry> refineFrom)
		{
			IEnumerable<FileSymbol> symbols = refineFrom != null
				? refineFrom.Cast<FileSymbolMatch>().Select(match => match.Symbol)
				: ((FileOutline) snapshot).Symbols;
			return FileSymbolMatcher.Match(query, symbols);
		}

		public bool CanRefine(string previousQuery, string query) => query.StartsWith(previousQuery, StringComparison.Ordinal);

		public string GetKey(IListEntry entry) => ((FileSymbolMatch) entry).Symbol.Key;

		public string Open(IListEntry entry, bool stayHere)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			FileSymbol symbol = ((FileSymbolMatch) entry).Symbol;
			IWpfTextView view = _view;
			if(view == null || view.IsClosed || !(_outline.Version is ITextSnapshot snapshot) || snapshot.TextBuffer != view.TextBuffer)
				return "The file is no longer open";

			ITextSnapshot current = view.TextSnapshot;
			SnapshotPoint name = new SnapshotPoint(snapshot, Math.Min(symbol.NamePosition, snapshot.Length)).TranslateTo(current, PointTrackingMode.Negative);
			SnapshotPoint start = new SnapshotPoint(snapshot, Math.Min(symbol.Start, snapshot.Length)).TranslateTo(current, PointTrackingMode.Negative);

			view.Selection.Clear();
			view.Caret.MoveTo(name);

			// Show the declaration from its start (attributes, signature) when it is not already in view.
			ITextViewLine startLine = view.TextViewLines?.GetTextViewLineContainingBufferPosition(start);
			ITextViewLine nameLine = view.TextViewLines?.GetTextViewLineContainingBufferPosition(name);
			if(startLine == null || startLine.VisibilityState != VisibilityState.FullyVisible
				|| nameLine == null || nameLine.VisibilityState != VisibilityState.FullyVisible)
			{
				double margin = Math.Min(view.ViewportHeight / 4, 3 * view.LineHeight);
				view.DisplayTextLineContainingBufferPosition(start, margin, ViewRelativePosition.Top);
			}

			if(!stayHere)
				FocusEditor(view);
			return null;
		}

		public void OnQueryChanged(string query)
		{
		}
		#endregion

		#region IDisposable
		public void Dispose()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_isDisposed)
				return;
			_isDisposed = true;
			ActiveViewTracker.ActiveViewChanged -= OnActiveViewChanged;
			SetView(null);
		}
		#endregion

		#region private methods: following the editor
		private void OnActiveViewChanged(object sender, EventArgs e)
		{
			SetView(ActiveViewTracker.ActiveView);
		}

		private void SetView(IWpfTextView view)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(ReferenceEquals(view, _view))
				return;

			if(_view != null)
			{
				_view.TextBuffer.Changed -= OnBufferChanged;
				_view.Caret.PositionChanged -= OnCaretPositionChanged;
				_view.LayoutChanged -= OnLayoutChanged;
			}

			_buildCancellation?.Cancel();
			_view = _isDisposed ? null : view;
			_statusDetail = null;

			if(_view != null)
			{
				_view.TextBuffer.Changed += OnBufferChanged;
				_view.Caret.PositionChanged += OnCaretPositionChanged;
				_view.LayoutChanged += OnLayoutChanged;
			}

			Publish(new FileOutline(GetFileName(_view), null, new FileSymbol[0]), isListing: _view != null);
			if(_view != null)
				ScheduleBuild(TimeSpan.Zero);
		}

		private void OnBufferChanged(object sender, TextContentChangedEventArgs e) => ScheduleBuild(RebuildDelay);
		private void OnCaretPositionChanged(object sender, CaretPositionChangedEventArgs e) => UpdateCurrent();

		private void OnLayoutChanged(object sender, TextViewLayoutChangedEventArgs e)
		{
			if(e.VerticalTranslation || e.OldViewState.ViewportTop != e.NewViewState.ViewportTop)
				UpdateCurrent();
		}

		/// <summary>Finds the member the caret is in, or the one mid-view when the caret is scrolled away.</summary>
		private void UpdateCurrent()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			string key = null;
			IWpfTextView view = _view;
			if(view != null && !view.IsClosed && !view.InLayout && _outline.Version is ITextSnapshot snapshot && snapshot.TextBuffer == view.TextBuffer)
			{
				SnapshotPoint position = view.Caret.Position.BufferPosition;
				try
				{
					if(view.Caret.ContainingTextViewLine.VisibilityState == VisibilityState.Unattached
						|| view.Caret.ContainingTextViewLine.VisibilityState == VisibilityState.Hidden)
					{
						ITextViewLine middle = view.TextViewLines?.GetTextViewLineContainingYCoordinate(view.ViewportTop + view.ViewportHeight / 2);
						if(middle != null)
							position = middle.Start;
					}
				}
				catch(InvalidOperationException)
				{
					// The view is between layouts; the caret will do.
				}

				int offset = position.TranslateTo(snapshot, PointTrackingMode.Negative).Position;
				key = _outline.FindAt(offset)?.Key;
			}

			if(string.Equals(key, _currentKey, StringComparison.Ordinal))
				return;
			_currentKey = key;
			CurrentKeyChanged?.Invoke(this, EventArgs.Empty);
		}

		private static string GetFileName(ITextView view)
		{
			if(view == null)
				return null;
			return view.TextBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument document) && document?.FilePath != null
				? Path.GetFileName(document.FilePath)
				: "this file";
		}

		/// <summary>The editor active before the tracker saw a focus change (when Gipper loaded after it opened).</summary>
		private static IWpfTextView FindActiveView()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			var textManager = Package.GetGlobalService(typeof(SVsTextManager)) as IVsTextManager;
			var componentModel = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
			if(textManager == null || componentModel == null || ErrorHandler.Failed(textManager.GetActiveView(0, null, out IVsTextView textView)) || textView == null)
				return null;
			return componentModel.GetService<IVsEditorAdaptersFactoryService>().GetWpfTextView(textView);
		}

		private static void FocusEditor(IWpfTextView view)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			var selection = Package.GetGlobalService(typeof(SVsShellMonitorSelection)) as IVsMonitorSelection;
			if(selection != null
				&& ErrorHandler.Succeeded(selection.GetCurrentElementValue((uint) VSConstants.VSSELELEMID.SEID_DocumentFrame, out object value))
				&& value is IVsWindowFrame documentFrame)
			{
				documentFrame.Show();
			}
			view.VisualElement.Focus();
		}
		#endregion

		#region private methods: listing
		private void ScheduleBuild(TimeSpan delay)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_buildCancellation?.Cancel();
			if(_view == null)
				return;

			_buildCancellation = new CancellationTokenSource();
			CancellationToken cancellationToken = _buildCancellation.Token;
			IWpfTextView view = _view;
			ITextSnapshot snapshot = view.TextSnapshot;

			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				try
				{
					if(delay > TimeSpan.Zero)
						await Task.Delay(delay, cancellationToken);
					await TaskScheduler.Default;

					Stopwatch stopwatch = Stopwatch.StartNew();
					IReadOnlyList<FileSymbol> symbols = await BuildAsync(snapshot, cancellationToken);
					TimeSpan elapsed = stopwatch.Elapsed;

					await _backgroundPriorityFactory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken);
					if(!ReferenceEquals(view, _view))
						return;

					if(symbols == null)
					{
						_statusDetail = "Not a C# or Visual Basic file";
						Publish(new FileOutline(GetFileName(view), snapshot, new FileSymbol[0]), isListing: false);
						return;
					}

					foreach(FileSymbol symbol in symbols)
						symbol.Icon = GetIcon(symbol.Kind, symbol.Accessibility);
					_statusDetail = $"listed in {elapsed.TotalMilliseconds:N0} ms";
					Publish(new FileOutline(GetFileName(view), snapshot, symbols), isListing: false);
				}
				catch(OperationCanceledException)
				{
				}
				catch(Exception ex)
				{
					Debug.WriteLine($"Gipper File Symbols listing failed: {ex}");
				}
			});
		}

		/// <summary>The file's symbols, or null when Roslyn does not know the file. Background thread.</summary>
		private static async Task<IReadOnlyList<FileSymbol>> BuildAsync(ITextSnapshot snapshot, CancellationToken cancellationToken)
		{
			Document document = snapshot.GetOpenDocumentInCurrentContextWithChanges();
			if(document == null)
				return null;

			// Declared symbols need only declarations bound, not method bodies; Roslyn caches the work between edits.
			SyntaxNode root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
			SemanticModel model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
			if(root == null || model == null)
				return null;
			return FileOutlineBuilder.Build(root, model, cancellationToken);
		}

		private void Publish(FileOutline outline, bool isListing)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_outline = outline;
			bool listingChanged = _isListing != isListing;
			_isListing = isListing;

			// The current member first, so the list selects it as it shows the new symbols.
			UpdateCurrent();
			SnapshotChanged?.Invoke(this, EventArgs.Empty);
			if(listingChanged)
				IsListingChanged?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>Visual Studio's image for a kind of symbol, e.g. MethodPrivate. UI thread.</summary>
		private ImageSource GetIcon(string kind, string accessibility)
		{
			string name = kind + accessibility;
			if(_icons.TryGetValue(name, out ImageSource icon))
				return icon;

			PropertyInfo property = typeof(KnownMonikers).GetProperty(name, BindingFlags.Public | BindingFlags.Static)
				?? typeof(KnownMonikers).GetProperty(kind, BindingFlags.Public | BindingFlags.Static);
			icon = property?.GetValue(null) is ImageMoniker moniker ? VsIcons.Load(moniker) : null;
			_icons[name] = icon;
			return icon;
		}
		#endregion
	}
}
