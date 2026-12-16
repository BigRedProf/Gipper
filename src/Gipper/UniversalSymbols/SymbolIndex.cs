using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.NavigateTo.Interfaces;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;

using Task = System.Threading.Tasks.Task;

namespace Gipper.UniversalSymbols
{
	/// <summary>
	/// A local copy of every symbol in the solution, gathered from Visual Studio's NavigateTo search (the index behind
	/// Go To All), so Universal Symbols can list and match everything instantly. See docs/universal-symbols.md.
	/// </summary>
	/// <remarks>
	/// NavigateTo needs a pattern and takes 0.1 to 2.5 seconds a search on a large solution, too slow per keystroke.
	/// So the copy is built by searching for each letter and <c>_</c> in turn, in the background, and kept fresh by:
	/// live searches for what is typed (<see cref="SearchLive"/>), re-searching the active document when a document
	/// is saved, and rebuilding when projects load or unload. Newer results replace older ones by
	/// <see cref="SymbolEntry.Key"/>. Create, use and dispose on the UI thread.
	/// </remarks>
	internal sealed class SymbolIndex : IVsSolutionEvents, IVsRunningDocTableEvents, IDisposable
	{
		#region fields
		private const string RebuildPatterns = "abcdefghijklmnopqrstuvwxyz_";

		// Solution and project events come in bursts while a solution loads; rebuild once things settle.
		private static readonly TimeSpan RebuildDelay = TimeSpan.FromSeconds(10);

		// A search cut short (the solution still loading, say) is retried after this, a few times.
		private static readonly TimeSpan IncompleteRetryDelay = TimeSpan.FromSeconds(60);
		private const int MaxIncompleteRetries = 3;

		private static readonly TimeSpan SearchTimeout = TimeSpan.FromMinutes(2);

		private readonly JoinableTaskFactory _joinableTaskFactory;

		// For work that should never delay typing: it waits until input is handled.
		private readonly JoinableTaskFactory _backgroundPriorityFactory;
		private readonly CancellationTokenSource _disposeCancellation = new CancellationTokenSource();
		private readonly IVsSolution _solution;
		private readonly IVsRunningDocumentTable _runningDocuments;
		private uint _solutionEventsCookie;
		private uint _runningDocumentsCookie;
		private List<INavigateToItemProvider> _providers;

		// Searches run one at a time: a provider handles a single search at once.
		private readonly ReentrantSemaphore _searchGate;

		// Symbols by key. Replaced (copy-on-write) under _gate; snapshots handed out are never mutated.
		private readonly object _gate = new object();
		private Dictionary<string, SymbolEntry> _symbols = new Dictionary<string, SymbolEntry>(StringComparer.Ordinal);
		private IReadOnlyList<SymbolEntry> _snapshot = new SymbolEntry[0];

		private readonly Dictionary<ImageMoniker, ImageSource> _icons = new Dictionary<ImageMoniker, ImageSource>();

		private CancellationTokenSource _rebuildCancellation;
		private CancellationTokenSource _liveCancellation;
		private int _incompleteRetries;
		private bool _isRebuilding;
		private string _lastIncompleteReason;
		private bool _isDisposed;
		#endregion

		#region constructors
		public SymbolIndex(JoinableTaskFactory joinableTaskFactory)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_joinableTaskFactory = joinableTaskFactory;
			_backgroundPriorityFactory = joinableTaskFactory.WithPriority(VsTaskRunContext.UIThreadBackgroundPriority);
			_searchGate = ReentrantSemaphore.Create(1, joinableTaskFactory.Context, ReentrantSemaphore.ReentrancyMode.NotRecognized);

			_solution = Package.GetGlobalService(typeof(SVsSolution)) as IVsSolution;
			if(_solution != null)
				ErrorHandler.ThrowOnFailure(_solution.AdviseSolutionEvents(this, out _solutionEventsCookie));
			_runningDocuments = Package.GetGlobalService(typeof(SVsRunningDocumentTable)) as IVsRunningDocumentTable;
			if(_runningDocuments != null)
				ErrorHandler.ThrowOnFailure(_runningDocuments.AdviseRunningDocTableEvents(this, out _runningDocumentsCookie));

			ScheduleRebuild(TimeSpan.Zero);
		}
		#endregion

		#region events
		/// <summary>Raised on the UI thread after <see cref="Snapshot"/> changes.</summary>
		public event EventHandler SnapshotChanged;

		/// <summary>Raised on the UI thread when <see cref="IsListing"/> changes.</summary>
		public event EventHandler IsListingChanged;
		#endregion

		#region properties
		/// <summary>Every known symbol. Replaced wholesale when symbols change, never mutated.</summary>
		public IReadOnlyList<SymbolEntry> Snapshot => _snapshot;

		/// <summary>Whether a full listing is under way.</summary>
		public bool IsListing => _isRebuilding;

		public TimeSpan LastFullListingTime { get; private set; }

		/// <summary>Why the last full listing was incomplete, or null.</summary>
		public string LastIncompleteReason => _lastIncompleteReason;
		#endregion

		#region methods
		/// <summary>
		/// Searches Visual Studio for <paramref name="query"/> right away and merges what it finds, so symbols added
		/// since the last listing show up as their names are typed. A newer call cancels an older one.
		/// </summary>
		public void SearchLive(string query)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_liveCancellation?.Cancel();

			string pattern = (query ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
			if(_isDisposed || pattern == null || pattern.Length < 2)
				return; // one letter is what a full listing already searched

			_liveCancellation = CancellationTokenSource.CreateLinkedTokenSource(_disposeCancellation.Token);
			CancellationToken cancellationToken = _liveCancellation.Token;
			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				try
				{
					SearchResult result = await SearchAsync(pattern, currentDocument: false, cancellationToken);
					await MergeAsync(result.Symbols, replaceAll: false, cancellationToken);
				}
				catch(OperationCanceledException)
				{
				}
				catch(Exception ex)
				{
					Debug.WriteLine($"Gipper Universal Symbols live search failed: {ex}");
				}
			});
		}

		public void Dispose()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_isDisposed)
				return;
			_isDisposed = true;

			_disposeCancellation.Cancel();
			if(_solution != null && _solutionEventsCookie != 0)
				_solution.UnadviseSolutionEvents(_solutionEventsCookie);
			if(_runningDocuments != null && _runningDocumentsCookie != 0)
				_runningDocuments.UnadviseRunningDocTableEvents(_runningDocumentsCookie);
		}
		#endregion

		#region private methods: listing
		private void ScheduleRebuild(TimeSpan delay)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_isDisposed)
				return;

			_rebuildCancellation?.Cancel();
			_rebuildCancellation = CancellationTokenSource.CreateLinkedTokenSource(_disposeCancellation.Token);
			CancellationToken cancellationToken = _rebuildCancellation.Token;

			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				try
				{
					await Task.Delay(delay, cancellationToken);
					await RebuildAsync(cancellationToken);
				}
				catch(OperationCanceledException)
				{
				}
				catch(Exception ex)
				{
					Debug.WriteLine($"Gipper Universal Symbols listing failed: {ex}");
				}
			});
		}

		/// <summary>
		/// Lists every symbol: one search per letter and <c>_</c>. Results show as they arrive, added to what was
		/// known; at the end the new listing replaces the old one, dropping symbols that no longer exist.
		/// </summary>
		private async Task RebuildAsync(CancellationToken cancellationToken)
		{
			await _backgroundPriorityFactory.SwitchToMainThreadAsync(cancellationToken);
			SetRebuilding(true);
			try
			{
				Stopwatch stopwatch = Stopwatch.StartNew();
				var listing = new List<SymbolEntry>();
				string incompleteReason = null;
				foreach(char letter in RebuildPatterns)
				{
					SearchResult result = await SearchAsync(letter.ToString(), currentDocument: false, cancellationToken);
					incompleteReason = incompleteReason ?? result.IncompleteReason;
					listing.AddRange(result.Symbols);
					await MergeAsync(result.Symbols, replaceAll: false, cancellationToken);
				}

				await MergeAsync(listing, replaceAll: true, cancellationToken);
				await _backgroundPriorityFactory.SwitchToMainThreadAsync(cancellationToken);
				LastFullListingTime = stopwatch.Elapsed;
				_lastIncompleteReason = incompleteReason;

				if(incompleteReason != null && _incompleteRetries < MaxIncompleteRetries)
				{
					++_incompleteRetries;
					ScheduleRebuild(IncompleteRetryDelay);
				}
				else if(incompleteReason == null)
				{
					_incompleteRetries = 0;
				}
			}
			finally
			{
				await _joinableTaskFactory.SwitchToMainThreadAsync();
				SetRebuilding(false);
			}
		}

		private void SetRebuilding(bool isRebuilding)
		{
			if(_isRebuilding == isRebuilding)
				return;
			_isRebuilding = isRebuilding;
			IsListingChanged?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>Re-lists the active document's symbols, after it was saved.</summary>
		private async Task RefreshActiveDocumentAsync(CancellationToken cancellationToken)
		{
			var symbols = new List<SymbolEntry>();
			foreach(char letter in RebuildPatterns)
			{
				SearchResult result = await SearchAsync(letter.ToString(), currentDocument: true, cancellationToken);
				symbols.AddRange(result.Symbols);
			}
			await MergeAsync(symbols, replaceAll: false, cancellationToken);
		}

		/// <summary>
		/// Adds symbols (replacing older ones with the same key), or with <paramref name="replaceAll"/> makes them
		/// the whole list, then publishes a new snapshot.
		/// </summary>
		private async Task MergeAsync(IReadOnlyList<SymbolEntry> symbols, bool replaceAll, CancellationToken cancellationToken)
		{
			if(symbols.Count == 0 && !replaceAll)
				return;

			await TaskScheduler.Default;
			IReadOnlyList<SymbolEntry> snapshot;
			lock(_gate)
			{
				var next = replaceAll
					? new Dictionary<string, SymbolEntry>(symbols.Count, StringComparer.Ordinal)
					: new Dictionary<string, SymbolEntry>(_symbols, StringComparer.Ordinal);
				foreach(SymbolEntry symbol in symbols)
					next[symbol.Key] = symbol;
				_symbols = next;
				snapshot = next.Values.ToArray();
				_snapshot = snapshot;
			}

			await _backgroundPriorityFactory.SwitchToMainThreadAsync(cancellationToken);
			SnapshotChanged?.Invoke(this, EventArgs.Empty);
		}
		#endregion

		#region private methods: NavigateTo
		private sealed class SearchResult
		{
			public SearchResult(IReadOnlyList<SymbolEntry> symbols, string incompleteReason)
			{
				Symbols = symbols;
				IncompleteReason = incompleteReason;
			}

			public IReadOnlyList<SymbolEntry> Symbols { get; }
			public string IncompleteReason { get; }
		}

		/// <summary>Runs one NavigateTo search across every provider and turns the items into symbols.</summary>
		private async Task<SearchResult> SearchAsync(string pattern, bool currentDocument, CancellationToken cancellationToken)
		{
			SearchResult result = null;
			await _searchGate.ExecuteAsync(async () => result = await SearchOneAtATimeAsync(pattern, currentDocument, cancellationToken), cancellationToken);
			return result;
		}

		private async Task<SearchResult> SearchOneAtATimeAsync(string pattern, bool currentDocument, CancellationToken cancellationToken)
		{
			await _backgroundPriorityFactory.SwitchToMainThreadAsync(cancellationToken);
			var items = new List<NavigateToItem>();
			string incompleteReason = null;

			foreach(INavigateToItemProvider provider in GetProviders())
			{
				var callback = new SearchCallback(currentDocument);
				using(var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
				{
					timeout.CancelAfter(SearchTimeout);
					provider.StartSearch(callback, pattern);
					try
					{
						await callback.Completed.WaitAsync().WithCancellation(timeout.Token);
					}
					catch(OperationCanceledException)
					{
						await _joinableTaskFactory.SwitchToMainThreadAsync();
						provider.StopSearch();
						cancellationToken.ThrowIfCancellationRequested();
						incompleteReason = incompleteReason ?? "a search timed out";
						continue;
					}
				}
				incompleteReason = incompleteReason ?? callback.IncompleteReason;
				items.AddRange(callback.Items);
			}

			// Item displays carry the description and icon; creating them is cheap. A search can return thousands of
			// items, so all per-item work stays off the UI thread.
			await TaskScheduler.Default;
			var withDisplays = items
				.Where(item => item.Kind != NavigateToItemKind.File && item.Kind != NavigateToItemKind.Line)
				.Select(item =>
				{
					INavigateToItemDisplay display = item.DisplayFactory?.CreateItemDisplay(item);
					return (Item: item, Display: display, Description: display?.AdditionalInformation, Moniker: GetMoniker(display));
				})
				.ToList();

			// Icons come from Visual Studio's image service, on the UI thread, once per kind of image.
			var newMonikers = withDisplays.Select(entry => entry.Moniker).Where(moniker => moniker.Guid != Guid.Empty).Distinct().ToList();
			lock(_icons)
				newMonikers.RemoveAll(moniker => _icons.ContainsKey(moniker));
			if(newMonikers.Count > 0)
			{
				await _backgroundPriorityFactory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken);
				foreach(ImageMoniker moniker in newMonikers)
					LoadIcon(moniker);
				await TaskScheduler.Default;
			}

			var symbols = withDisplays
				.Select(entry => new SymbolEntry(entry.Item.Name, entry.Item.Kind, entry.Description, entry.Display, FindIcon(entry.Moniker)))
				.ToArray();
			return new SearchResult(symbols, incompleteReason);
		}

		private IReadOnlyList<INavigateToItemProvider> GetProviders()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_providers != null)
				return _providers;

			_providers = new List<INavigateToItemProvider>();
			var componentModel = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
			if(componentModel == null)
				return _providers;

			foreach(INavigateToItemProviderFactory factory in componentModel.GetExtensions<INavigateToItemProviderFactory>())
			{
				try
				{
					if(factory.TryCreateNavigateToItemProvider(ServiceProvider.GlobalProvider, out INavigateToItemProvider provider) && provider != null)
						_providers.Add(provider);
				}
				catch(Exception ex)
				{
					Debug.WriteLine($"Gipper Universal Symbols: {factory.GetType().FullName} failed: {ex.Message}");
				}
			}
			return _providers;
		}

		private static ImageMoniker GetMoniker(INavigateToItemDisplay display)
		{
			try
			{
				return display is INavigateToItemDisplay3 display3 ? display3.GlyphMoniker : default(ImageMoniker);
			}
			catch(Exception ex)
			{
				Debug.WriteLine($"Gipper Universal Symbols: no glyph: {ex.Message}");
				return default(ImageMoniker);
			}
		}

		private ImageSource FindIcon(ImageMoniker moniker)
		{
			lock(_icons)
				return _icons.TryGetValue(moniker, out ImageSource icon) ? icon : null;
		}

		private void LoadIcon(ImageMoniker moniker)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			ImageSource icon = null;
			try
			{
				var imageService = Package.GetGlobalService(typeof(SVsImageService)) as IVsImageService2;
				var attributes = new ImageAttributes
				{
					StructSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ImageAttributes)),
					ImageType = (uint) _UIImageType.IT_Bitmap,
					Format = (uint) _UIDataFormat.DF_WPF,
					LogicalWidth = 16,
					LogicalHeight = 16,
					// Lets the service adapt the image to the theme's background.
					Background = (uint) ColorToBgr(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey)),
					Flags = unchecked((uint) _ImageAttributesFlags.IAF_RequiredFlags | (uint) _ImageAttributesFlags.IAF_Background),
				};
				IVsUIObject image = imageService?.GetImage(moniker, attributes);
				if(image != null && ErrorHandler.Succeeded(image.get_Data(out object data)))
				{
					icon = data as ImageSource;
					icon?.Freeze();
				}
			}
			catch(Exception ex)
			{
				Debug.WriteLine($"Gipper Universal Symbols: no icon: {ex.Message}");
			}

			lock(_icons)
				_icons[moniker] = icon;
		}

		private static int ColorToBgr(System.Drawing.Color color)
		{
			return color.R | (color.G << 8) | (color.B << 16);
		}
		#endregion

		#region IVsSolutionEvents
		int IVsSolutionEvents.OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded) => OnSolutionChanged();
		int IVsSolutionEvents.OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel) => VSConstants.S_OK;
		int IVsSolutionEvents.OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved) => OnSolutionChanged();
		int IVsSolutionEvents.OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy) => OnSolutionChanged();
		int IVsSolutionEvents.OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel) => VSConstants.S_OK;
		int IVsSolutionEvents.OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy) => OnSolutionChanged();
		int IVsSolutionEvents.OnAfterOpenSolution(object pUnkReserved, int fNewSolution) => OnSolutionChanged();
		int IVsSolutionEvents.OnQueryCloseSolution(object pUnkReserved, ref int pfCancel) => VSConstants.S_OK;
		int IVsSolutionEvents.OnBeforeCloseSolution(object pUnkReserved) => VSConstants.S_OK;

		int IVsSolutionEvents.OnAfterCloseSolution(object pUnkReserved)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_rebuildCancellation?.Cancel();
			_ = _joinableTaskFactory.RunAsync(() => MergeAsync(new SymbolEntry[0], replaceAll: true, _disposeCancellation.Token));
			return VSConstants.S_OK;
		}

		private int OnSolutionChanged()
		{
			_incompleteRetries = 0;
			ScheduleRebuild(RebuildDelay);
			return VSConstants.S_OK;
		}
		#endregion

		#region IVsRunningDocTableEvents
		int IVsRunningDocTableEvents.OnAfterSave(uint docCookie)
		{
			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				try
				{
					await RefreshActiveDocumentAsync(_disposeCancellation.Token);
				}
				catch(OperationCanceledException)
				{
				}
				catch(Exception ex)
				{
					Debug.WriteLine($"Gipper Universal Symbols refresh after save failed: {ex}");
				}
			});
			return VSConstants.S_OK;
		}

		int IVsRunningDocTableEvents.OnAfterFirstDocumentLock(uint docCookie, uint dwRDTLockType, uint dwReadLocksRemaining, uint dwEditLocksRemaining) => VSConstants.S_OK;
		int IVsRunningDocTableEvents.OnBeforeLastDocumentUnlock(uint docCookie, uint dwRDTLockType, uint dwReadLocksRemaining, uint dwEditLocksRemaining) => VSConstants.S_OK;
		int IVsRunningDocTableEvents.OnAfterAttributeChange(uint docCookie, uint grfAttribs) => VSConstants.S_OK;
		int IVsRunningDocTableEvents.OnBeforeDocumentWindowShow(uint docCookie, int fFirstShow, IVsWindowFrame pFrame) => VSConstants.S_OK;
		int IVsRunningDocTableEvents.OnAfterDocumentWindowHide(uint docCookie, IVsWindowFrame pFrame) => VSConstants.S_OK;
		#endregion

		#region nested types
		/// <summary>Collects one provider's results for one search; called on any thread.</summary>
		private sealed class SearchCallback : INavigateToCallback, INavigateToCallback2
		{
			private readonly object _gate = new object();
			private readonly List<NavigateToItem> _items = new List<NavigateToItem>();

			public SearchCallback(bool currentDocument)
			{
				Options = new SearchOptions(currentDocument);
			}

			public AsyncManualResetEvent Completed { get; } = new AsyncManualResetEvent();
			public string IncompleteReason { get; private set; }
			public INavigateToOptions Options { get; }

			public IReadOnlyList<NavigateToItem> Items
			{
				get
				{
					lock(_gate)
						return _items.ToArray();
				}
			}

			public void AddItem(NavigateToItem item)
			{
				lock(_gate)
					_items.Add(item);
			}

			public void Done() => Completed.Set();

			public void Done(IncompleteReason reason)
			{
				IncompleteReason = reason.ToString();
				Completed.Set();
			}

			public void Done(string message)
			{
				IncompleteReason = message;
				Completed.Set();
			}

			public void Invalidate() { }
			public void ReportProgress(int current, int maximum) { }
		}

		private sealed class SearchOptions : INavigateToOptions2
		{
			public SearchOptions(bool currentDocument)
			{
				SearchCurrentDocument = currentDocument;
			}

			public bool HideExternalItems => true;
			public bool SearchCurrentDocument { get; }
		}
		#endregion
	}
}
