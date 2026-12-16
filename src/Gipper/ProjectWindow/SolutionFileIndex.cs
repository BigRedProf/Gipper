using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;

using Task = System.Threading.Tasks.Task;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// The files that belong to what is open: with a solution, every file item of every loaded project plus solution
	/// items, read from Visual Studio's project hierarchy; with a folder (File > Open > Folder), the folder's files
	/// as <see cref="FolderFileLister"/> lists them. Kept current by solution, project-document and file-system
	/// events.
	/// </summary>
	/// <remarks>
	/// Speed matters here, because solutions run to tens of thousands of files:
	/// <list type="bullet">
	/// <item>Each project's files are kept separately, so an event about one project rewalks only that project.</item>
	/// <item><see cref="IVsHierarchy"/> must be walked on the UI thread. The walk runs at background priority, in
	/// short slices, so keystrokes and painting always come first.</item>
	/// <item>Virtual nodes (Dependencies, References and the like) have no file path, and their subtrees, which can
	/// be large, are skipped.</item>
	/// <item>Checking paths against the disk and preparing <see cref="SolutionFile"/>s happens on a background
	/// thread, once per path.</item>
	/// </list>
	/// Create, use and dispose on the UI thread.
	/// </remarks>
	internal sealed class SolutionFileIndex : IVsSolutionEvents, IVsSolutionEvents7, IVsTrackProjectDocumentsEvents2, IDisposable
	{
		#region fields
		// Coalesces bursts of events (opening a solution raises several per project) into one pass.
		private static readonly TimeSpan ChangeDelay = TimeSpan.FromMilliseconds(300);

		// UI-thread time a hierarchy walk takes before letting Visual Studio process other work.
		private static readonly TimeSpan SliceBudget = TimeSpan.FromMilliseconds(10);

		private readonly JoinableTaskFactory _joinableTaskFactory;
		private readonly JoinableTaskFactory _backgroundPriorityFactory;
		private readonly IVsSolution _solution;
		private readonly IVsTrackProjectDocuments2 _trackProjectDocuments;
		private readonly CancellationTokenSource _disposeCancellation = new CancellationTokenSource();
		private uint _solutionEventsCookie;
		private uint _trackProjectDocumentsCookie;

		// UI-thread state. Each loaded hierarchy's file paths, as the project reports them.
		private readonly Dictionary<IVsHierarchy, string[]> _projectPaths = new Dictionary<IVsHierarchy, string[]>();
		private readonly HashSet<IVsHierarchy> _dirtyProjects = new HashSet<IVsHierarchy>();
		private bool _dirtyAll;
		private bool _dirtyPublish;
		private bool _isPumping;
		private string _folderRoot;
		private IReadOnlyList<string> _folderPaths = new string[0];
		private FileSystemWatcher _folderWatcher;

		// Used only by the pump, one pass at a time: prepared files by reported path, for one root.
		private readonly Dictionary<string, SolutionFile> _knownFiles = new Dictionary<string, SolutionFile>(StringComparer.OrdinalIgnoreCase);
		private string _knownRoot;

		private IReadOnlyList<SolutionFile> _files = new SolutionFile[0];
		private bool _isDisposed;
		#endregion

		#region constructors
		public SolutionFileIndex(JoinableTaskFactory joinableTaskFactory)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			_joinableTaskFactory = joinableTaskFactory;
			_backgroundPriorityFactory = joinableTaskFactory.WithPriority(VsTaskRunContext.UIThreadBackgroundPriority);
			_solution = (IVsSolution) Package.GetGlobalService(typeof(SVsSolution));
			_trackProjectDocuments = (IVsTrackProjectDocuments2) Package.GetGlobalService(typeof(SVsTrackProjectDocuments));

			if(_solution != null)
				ErrorHandler.ThrowOnFailure(_solution.AdviseSolutionEvents(this, out _solutionEventsCookie));
			if(_trackProjectDocuments != null)
				ErrorHandler.ThrowOnFailure(_trackProjectDocuments.AdviseTrackProjectDocumentsEvents(this, out _trackProjectDocumentsCookie));

			MarkAllDirty();
		}
		#endregion

		#region events
		/// <summary>Raised on the UI thread after <see cref="Files"/> changes.</summary>
		public event EventHandler FilesChanged;

		/// <summary>Raised on the UI thread when <see cref="IsListing"/> changes.</summary>
		public event EventHandler IsListingChanged;
		#endregion

		#region properties
		/// <summary>The files. Replaced wholesale when they change, never mutated.</summary>
		public IReadOnlyList<SolutionFile> Files => _files;

		/// <summary>Whether the files are being (re)listed right now.</summary>
		public bool IsListing => _isPumping;

		/// <summary>How long the last complete listing took, for the status line.</summary>
		public TimeSpan LastFullListingTime { get; private set; }
		#endregion

		#region methods
		public void Dispose()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_isDisposed)
				return;
			_isDisposed = true;

			_disposeCancellation.Cancel();
			StopWatchingFolder();
			if(_solution != null && _solutionEventsCookie != 0)
				_solution.UnadviseSolutionEvents(_solutionEventsCookie);
			if(_trackProjectDocuments != null && _trackProjectDocumentsCookie != 0)
				_trackProjectDocuments.UnadviseTrackProjectDocumentsEvents(_trackProjectDocumentsCookie);
		}
		#endregion

		#region private methods: scheduling
		private void MarkAllDirty()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_dirtyAll = true;
			_dirtyProjects.Clear();
			StartPump();
		}

		private void MarkProjectDirty(IVsHierarchy hierarchy)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(hierarchy == null || _folderRoot != null)
				return;
			if(!_dirtyAll)
				_dirtyProjects.Add(hierarchy);
			StartPump();
		}

		private void ForgetProject(IVsHierarchy hierarchy)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(hierarchy == null)
				return;
			_dirtyProjects.Remove(hierarchy);
			if(_projectPaths.Remove(hierarchy))
			{
				_dirtyPublish = true;
				StartPump();
			}
		}

		private void ForgetEverything()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_projectPaths.Clear();
			_dirtyProjects.Clear();
			_dirtyAll = false;
			_folderRoot = null;
			_folderPaths = new string[0];
			StopWatchingFolder();
			_dirtyPublish = true;
			StartPump();
		}

		/// <summary>
		/// Starts the single loop that works off dirty state, unless it is already running. Events only mark state
		/// dirty; the loop does the work, so a burst of events costs one pass.
		/// </summary>
		private void StartPump()
		{
			if(_isPumping || _isDisposed)
				return;
			_isPumping = true;
			IsListingChanged?.Invoke(this, EventArgs.Empty);

			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				try
				{
					await PumpAsync(_disposeCancellation.Token);
				}
				catch(OperationCanceledException)
				{
					// Disposed.
				}
				catch(Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Gipper Project Window failed to list files: {ex}");
				}
				finally
				{
					_isPumping = false;
					IsListingChanged?.Invoke(this, EventArgs.Empty);
				}
			});
		}

		private async Task PumpAsync(CancellationToken cancellationToken)
		{
			while(true)
			{
				await Task.Delay(ChangeDelay, cancellationToken);
				await _backgroundPriorityFactory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken);

				if(!_dirtyAll && _dirtyProjects.Count == 0 && !_dirtyPublish)
					return;

				bool all = _dirtyAll;
				IVsHierarchy[] projects = _dirtyProjects.ToArray();
				_dirtyAll = false;
				_dirtyProjects.Clear();
				_dirtyPublish = false;

				Stopwatch stopwatch = Stopwatch.StartNew();
				if(all)
					await ListEverythingAsync(cancellationToken);
				else
				{
					foreach(IVsHierarchy project in projects)
						_projectPaths[project] = await WalkHierarchyAsync(project, cancellationToken);
				}

				string root = _folderRoot ?? GetSolutionDirectory();
				List<string> paths = _folderRoot != null
					? _folderPaths.ToList()
					: _projectPaths.Values.SelectMany(p => p).ToList();
				await PublishAsync(root, paths, cancellationToken);

				if(all)
					LastFullListingTime = stopwatch.Elapsed;
			}
		}
		#endregion

		#region private methods: listing
		private async Task ListEverythingAsync(CancellationToken cancellationToken)
		{
			await _backgroundPriorityFactory.SwitchToMainThreadAsync(cancellationToken);

			if(_folderRoot == null && IsInOpenFolderMode())
				_folderRoot = GetOpenFolderPath();

			if(_folderRoot != null)
			{
				string root = _folderRoot;
				StartWatchingFolder(root);
				await TaskScheduler.Default;
				IReadOnlyList<string> paths = FolderFileLister.List(root, "git", GetBundledGitPath());
				await _joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
				if(string.Equals(root, _folderRoot, StringComparison.OrdinalIgnoreCase))
					_folderPaths = paths;
				return;
			}

			_projectPaths.Clear();
			if(_solution == null)
				return;
			foreach(IVsHierarchy hierarchy in GetLoadedHierarchies())
				_projectPaths[hierarchy] = await WalkHierarchyAsync(hierarchy, cancellationToken);
		}

		private IEnumerable<IVsHierarchy> GetLoadedHierarchies()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			// Includes nested projects and solution folders (whose items are the solution items).
			Guid ignored = Guid.Empty;
			if(ErrorHandler.Failed(_solution.GetProjectEnum((uint) __VSENUMPROJFLAGS.EPF_LOADEDINSOLUTION, ref ignored, out IEnumHierarchies enumerator)) || enumerator == null)
				return new IVsHierarchy[0];

			var hierarchies = new List<IVsHierarchy>();
			var buffer = new IVsHierarchy[1];
			while(enumerator.Next(1, buffer, out uint fetched) == VSConstants.S_OK && fetched == 1)
				hierarchies.Add(buffer[0]);
			return hierarchies;
		}

		/// <summary>The file paths of one hierarchy, as it reports them.</summary>
		private async Task<string[]> WalkHierarchyAsync(IVsHierarchy hierarchy, CancellationToken cancellationToken)
		{
			await _backgroundPriorityFactory.SwitchToMainThreadAsync(cancellationToken);

			var paths = new List<string>();
			var pending = new Stack<uint>();
			pending.Push(GetItemIdProperty(hierarchy, VSConstants.VSITEMID_ROOT, (int) __VSHPROPID.VSHPROPID_FirstChild));
			Stopwatch slice = Stopwatch.StartNew();

			while(pending.Count > 0)
			{
				if(slice.Elapsed > SliceBudget)
				{
					await _backgroundPriorityFactory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken);
					slice.Restart();
				}

				uint itemId = pending.Pop();
				if(itemId == VSConstants.VSITEMID_NIL)
					continue;
				pending.Push(GetItemIdProperty(hierarchy, itemId, (int) __VSHPROPID.VSHPROPID_NextSibling));

				if(IsFlagSet(hierarchy, itemId, (int) __VSHPROPID.VSHPROPID_IsNonMemberItem))
					continue;

				// Files and folders have a rooted path. Virtual nodes do not, and their subtrees (Dependencies, with
				// every package and analyzer under it) are skipped. A nested project's node is walked separately, as
				// its own hierarchy; listing it twice would be harmless, since paths are deduplicated.
				string path = GetDocumentPath(hierarchy, itemId);
				if(!IsRootedPath(path))
					continue;

				// Folders have children; so do files with dependents (Form.Designer.cs under Form.cs).
				pending.Push(GetItemIdProperty(hierarchy, itemId, (int) __VSHPROPID.VSHPROPID_FirstChild));

				// A folder is reported with a trailing separator, or is weeded out later for not being a file.
				char last = path[path.Length - 1];
				if(last != '\\' && last != '/')
					paths.Add(path);
			}
			return paths.ToArray();
		}

		/// <summary>
		/// Prepares <see cref="SolutionFile"/>s for the paths (off the UI thread, reusing earlier work) and publishes
		/// them when the list changed.
		/// </summary>
		private async Task PublishAsync(string root, List<string> paths, CancellationToken cancellationToken)
		{
			await TaskScheduler.Default;

			if(!string.Equals(root, _knownRoot, StringComparison.OrdinalIgnoreCase))
			{
				_knownFiles.Clear();
				_knownRoot = root;
			}

			// Only paths not seen before touch the disk. A path that does not exist is checked again next time.
			List<string> newPaths = paths.Where(path => !_knownFiles.ContainsKey(path)).ToList();
			foreach(KeyValuePair<string, string> found in GetExistingFilesWithDiskCasing(newPaths))
				_knownFiles[found.Key] = new SolutionFile(found.Value, root);

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var files = new List<SolutionFile>(paths.Count);
			foreach(string path in paths)
			{
				if(seen.Add(path) && _knownFiles.TryGetValue(path, out SolutionFile file))
					files.Add(file);
			}

			await _joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			if(IsSameFiles(_files, files))
				return;

			_files = files.ToArray();
			FilesChanged?.Invoke(this, EventArgs.Empty);
		}

		private static bool IsSameFiles(IReadOnlyList<SolutionFile> current, List<SolutionFile> next)
		{
			if(current.Count != next.Count)
				return false;
			var currentSet = new HashSet<SolutionFile>(current);
			return next.All(currentSet.Contains);
		}

		/// <summary>
		/// Of the given paths, those that are files on disk, each paired with its path cased as on disk (a project
		/// system may report names lowercased, which would lose the word humps that matching relies on). Lists each
		/// directory once rather than probing every file.
		/// </summary>
		private static IEnumerable<KeyValuePair<string, string>> GetExistingFilesWithDiskCasing(IEnumerable<string> paths)
		{
			var directories = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
			foreach(string path in paths)
			{
				if(!IsRootedPath(path))
					continue;

				string directory = Path.GetDirectoryName(path);
				if(directory == null)
					continue;

				if(!directories.TryGetValue(directory, out Dictionary<string, string> filesByName))
				{
					filesByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					try
					{
						foreach(string file in Directory.EnumerateFiles(directory))
							filesByName[Path.GetFileName(file)] = Path.GetFileName(file);
					}
					catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
					{
						// Missing or unreadable directory: its files are left out.
					}
					directories.Add(directory, filesByName);
				}

				if(filesByName.TryGetValue(Path.GetFileName(path), out string diskName))
					yield return new KeyValuePair<string, string>(path, Path.Combine(directory, diskName));
			}
		}
		#endregion

		#region private methods: open folder
		private bool IsInOpenFolderMode()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			return _solution != null
				&& ErrorHandler.Succeeded(_solution.GetProperty((int) __VSPROPID7.VSPROPID_IsInOpenFolderMode, out object value))
				&& value is bool isOpenFolder && isOpenFolder;
		}

		private string GetOpenFolderPath()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			string directory = GetSolutionDirectory();
			if(!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
				return directory.TrimEnd('\\', '/');

			// DTE reports the open folder as the solution's full name.
			string fullName = (Package.GetGlobalService(typeof(EnvDTE.DTE)) as EnvDTE.DTE)?.Solution?.FullName;
			return !string.IsNullOrEmpty(fullName) && Directory.Exists(fullName) ? fullName.TrimEnd('\\', '/') : null;
		}

		private void StartWatchingFolder(string root)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_folderWatcher != null && string.Equals(_folderWatcher.Path, root, StringComparison.OrdinalIgnoreCase))
				return;
			StopWatchingFolder();

			try
			{
				var watcher = new FileSystemWatcher(root)
				{
					IncludeSubdirectories = true,
					NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
					InternalBufferSize = 64 * 1024,
				};
				watcher.Created += (sender, e) => OnFolderChanged(root, e.FullPath);
				watcher.Deleted += (sender, e) => OnFolderChanged(root, e.FullPath);
				watcher.Renamed += (sender, e) => OnFolderChanged(root, e.FullPath);
				watcher.Error += (sender, e) => OnFolderChanged(root, null); // buffer overflow: relist
				watcher.EnableRaisingEvents = true;
				_folderWatcher = watcher;
			}
			catch(Exception ex) when(ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException)
			{
				System.Diagnostics.Debug.WriteLine($"Gipper Project Window cannot watch {root}: {ex.Message}");
			}
		}

		private void StopWatchingFolder()
		{
			_folderWatcher?.Dispose();
			_folderWatcher = null;
		}

		// Raised on a thread-pool thread.
		private void OnFolderChanged(string root, string path)
		{
			if(path != null && FolderFileLister.IsExcludedPath(root, path))
				return;

			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				await _joinableTaskFactory.SwitchToMainThreadAsync(_disposeCancellation.Token);
				if(!_isDisposed && string.Equals(root, _folderRoot, StringComparison.OrdinalIgnoreCase))
					MarkAllDirty();
			});
		}

		private static string GetBundledGitPath()
		{
			// Visual Studio ships its own git, for machines that have none on PATH.
			return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
				@"CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git\cmd\git.exe");
		}
		#endregion

		#region private methods: hierarchy helpers
		private string GetSolutionDirectory()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			return _solution != null && ErrorHandler.Succeeded(_solution.GetSolutionInfo(out string directory, out _, out _))
				? directory
				: null;
		}

		private static string GetDocumentPath(IVsHierarchy hierarchy, uint itemId)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			// Prefer the project's document moniker: the canonical name is lowercased by some project systems (the
			// SDK-style one among them).
			if(hierarchy is IVsProject project && ErrorHandler.Succeeded(project.GetMkDocument(itemId, out string document)) && !string.IsNullOrEmpty(document))
				return document;

			return ErrorHandler.Succeeded(hierarchy.GetCanonicalName(itemId, out string canonicalName)) ? canonicalName : null;
		}

		private static bool IsRootedPath(string path)
		{
			if(string.IsNullOrEmpty(path))
				return false;
			try
			{
				return Path.IsPathRooted(path);
			}
			catch(ArgumentException)
			{
				return false; // monikers of virtual nodes may contain characters paths cannot
			}
		}

		private static uint GetItemIdProperty(IVsHierarchy hierarchy, uint itemId, int propertyId)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			if(ErrorHandler.Failed(hierarchy.GetProperty(itemId, propertyId, out object value)) || value == null)
				return VSConstants.VSITEMID_NIL;

			// Hierarchies return item ids as int or uint depending on the project system.
			return value is int intValue ? unchecked((uint) intValue) : Convert.ToUInt32(value);
		}

		private static bool IsFlagSet(IVsHierarchy hierarchy, uint itemId, int propertyId)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			return ErrorHandler.Succeeded(hierarchy.GetProperty(itemId, propertyId, out object value)) && value is bool flag && flag;
		}

		private int OnProjectsChanged(IVsProject[] projects)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			foreach(IVsProject project in projects ?? new IVsProject[0])
				MarkProjectDirty(project as IVsHierarchy);
			return VSConstants.S_OK;
		}
		#endregion

		#region IVsSolutionEvents
		int IVsSolutionEvents.OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded)
		{
			MarkProjectDirty(pHierarchy);
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel) => VSConstants.S_OK;

		int IVsSolutionEvents.OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved)
		{
			ForgetProject(pHierarchy);
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy)
		{
			ForgetProject(pStubHierarchy);
			MarkProjectDirty(pRealHierarchy);
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel) => VSConstants.S_OK;

		int IVsSolutionEvents.OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy)
		{
			ForgetProject(pRealHierarchy);
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnAfterOpenSolution(object pUnkReserved, int fNewSolution)
		{
			MarkAllDirty();
			return VSConstants.S_OK;
		}

		int IVsSolutionEvents.OnQueryCloseSolution(object pUnkReserved, ref int pfCancel) => VSConstants.S_OK;
		int IVsSolutionEvents.OnBeforeCloseSolution(object pUnkReserved) => VSConstants.S_OK;

		int IVsSolutionEvents.OnAfterCloseSolution(object pUnkReserved)
		{
			ForgetEverything();
			return VSConstants.S_OK;
		}
		#endregion

		#region IVsSolutionEvents7
		void IVsSolutionEvents7.OnAfterOpenFolder(string folderPath)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_folderRoot = string.IsNullOrEmpty(folderPath) ? null : folderPath.TrimEnd('\\', '/');
			MarkAllDirty();
		}

		void IVsSolutionEvents7.OnBeforeCloseFolder(string folderPath) { }
		void IVsSolutionEvents7.OnQueryCloseFolder(string folderPath, ref int pfCancel) { }

		void IVsSolutionEvents7.OnAfterCloseFolder(string folderPath)
		{
			ForgetEverything();
		}

		void IVsSolutionEvents7.OnAfterLoadAllDeferredProjects()
		{
			MarkAllDirty();
		}
		#endregion

		#region IVsTrackProjectDocumentsEvents2
		int IVsTrackProjectDocumentsEvents2.OnAfterAddFilesEx(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDFILEFLAGS[] rgFlags) => OnProjectsChanged(rgpProjects);
		int IVsTrackProjectDocumentsEvents2.OnAfterAddDirectoriesEx(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDDIRECTORYFLAGS[] rgFlags) => OnProjectsChanged(rgpProjects);
		int IVsTrackProjectDocumentsEvents2.OnAfterRemoveFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEFILEFLAGS[] rgFlags) => OnProjectsChanged(rgpProjects);
		int IVsTrackProjectDocumentsEvents2.OnAfterRemoveDirectories(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEDIRECTORYFLAGS[] rgFlags) => OnProjectsChanged(rgpProjects);
		int IVsTrackProjectDocumentsEvents2.OnAfterRenameFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEFILEFLAGS[] rgFlags) => OnProjectsChanged(rgpProjects);
		int IVsTrackProjectDocumentsEvents2.OnAfterRenameDirectories(int cProjects, int cDirs, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEDIRECTORYFLAGS[] rgFlags) => OnProjectsChanged(rgpProjects);
		int IVsTrackProjectDocumentsEvents2.OnQueryAddFiles(IVsProject pProject, int cFiles, string[] rgpszMkDocuments, VSQUERYADDFILEFLAGS[] rgFlags, VSQUERYADDFILERESULTS[] pSummaryResult, VSQUERYADDFILERESULTS[] rgResults) => VSConstants.S_OK;
		int IVsTrackProjectDocumentsEvents2.OnQueryAddDirectories(IVsProject pProject, int cDirectories, string[] rgpszMkDocuments, VSQUERYADDDIRECTORYFLAGS[] rgFlags, VSQUERYADDDIRECTORYRESULTS[] pSummaryResult, VSQUERYADDDIRECTORYRESULTS[] rgResults) => VSConstants.S_OK;
		int IVsTrackProjectDocumentsEvents2.OnQueryRemoveFiles(IVsProject pProject, int cFiles, string[] rgpszMkDocuments, VSQUERYREMOVEFILEFLAGS[] rgFlags, VSQUERYREMOVEFILERESULTS[] pSummaryResult, VSQUERYREMOVEFILERESULTS[] rgResults) => VSConstants.S_OK;
		int IVsTrackProjectDocumentsEvents2.OnQueryRemoveDirectories(IVsProject pProject, int cDirectories, string[] rgpszMkDocuments, VSQUERYREMOVEDIRECTORYFLAGS[] rgFlags, VSQUERYREMOVEDIRECTORYRESULTS[] pSummaryResult, VSQUERYREMOVEDIRECTORYRESULTS[] rgResults) => VSConstants.S_OK;
		int IVsTrackProjectDocumentsEvents2.OnQueryRenameFiles(IVsProject pProject, int cFiles, string[] rgszMkOldNames, string[] rgszMkNewNames, VSQUERYRENAMEFILEFLAGS[] rgFlags, VSQUERYRENAMEFILERESULTS[] pSummaryResult, VSQUERYRENAMEFILERESULTS[] rgResults) => VSConstants.S_OK;
		int IVsTrackProjectDocumentsEvents2.OnQueryRenameDirectories(IVsProject pProject, int cDirs, string[] rgszMkOldNames, string[] rgszMkNewNames, VSQUERYRENAMEDIRECTORYFLAGS[] rgFlags, VSQUERYRENAMEDIRECTORYRESULTS[] pSummaryResult, VSQUERYRENAMEDIRECTORYRESULTS[] rgResults) => VSConstants.S_OK;
		int IVsTrackProjectDocumentsEvents2.OnAfterSccStatusChanged(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, uint[] rgdwSccStatus) => VSConstants.S_OK;
		#endregion
	}
}
