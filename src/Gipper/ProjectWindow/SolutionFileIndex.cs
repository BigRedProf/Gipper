using System;
using System.Collections.Generic;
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
	/// The files that belong to the open solution: every file item of every loaded project, plus solution items,
	/// read from Visual Studio's project hierarchy. Kept current by solution and project-document events.
	/// </summary>
	/// <remarks>
	/// Walking <see cref="IVsHierarchy"/> requires the UI thread, so the walk yields to the UI every so often;
	/// checking that paths are files and building <see cref="SolutionFile"/>s happens on a background thread.
	/// Create, use and dispose on the UI thread.
	/// </remarks>
	internal sealed class SolutionFileIndex : IVsSolutionEvents, IVsTrackProjectDocumentsEvents2, IDisposable
	{
		#region fields
		// Coalesce bursts of events (opening a solution raises one per project) into one walk.
		private static readonly TimeSpan EventRefreshDelay = TimeSpan.FromMilliseconds(500);

		// Hierarchy items to visit before giving the UI thread a chance to process input.
		private const int ItemsPerSlice = 250;

		private readonly JoinableTaskFactory _joinableTaskFactory;
		private readonly IVsSolution _solution;
		private readonly IVsTrackProjectDocuments2 _trackProjectDocuments;
		private uint _solutionEventsCookie;
		private uint _trackProjectDocumentsCookie;

		private CancellationTokenSource _refreshCancellation;
		private IReadOnlyList<SolutionFile> _files = new SolutionFile[0];
		private bool _isDisposed;
		#endregion

		#region constructors
		public SolutionFileIndex(JoinableTaskFactory joinableTaskFactory)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			_joinableTaskFactory = joinableTaskFactory;
			_solution = (IVsSolution) Package.GetGlobalService(typeof(SVsSolution));
			_trackProjectDocuments = (IVsTrackProjectDocuments2) Package.GetGlobalService(typeof(SVsTrackProjectDocuments));

			if(_solution != null)
				ErrorHandler.ThrowOnFailure(_solution.AdviseSolutionEvents(this, out _solutionEventsCookie));
			if(_trackProjectDocuments != null)
				ErrorHandler.ThrowOnFailure(_trackProjectDocuments.AdviseTrackProjectDocumentsEvents(this, out _trackProjectDocumentsCookie));

			RequestRefresh(TimeSpan.Zero);
		}
		#endregion

		#region events
		/// <summary>Raised on the UI thread after <see cref="Files"/> changes.</summary>
		public event EventHandler FilesChanged;
		#endregion

		#region properties
		/// <summary>The solution's files. Replaced wholesale on refresh, never mutated.</summary>
		public IReadOnlyList<SolutionFile> Files => _files;
		#endregion

		#region methods
		/// <summary>Rebuilds the list after <paramref name="delay"/>, superseding any refresh already pending.</summary>
		public void RequestRefresh(TimeSpan delay)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_isDisposed)
				return;

			_refreshCancellation?.Cancel();
			_refreshCancellation = new CancellationTokenSource();
			CancellationToken cancellationToken = _refreshCancellation.Token;

			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				try
				{
					if(delay > TimeSpan.Zero)
						await Task.Delay(delay, cancellationToken);
					await RefreshAsync(cancellationToken);
				}
				catch(OperationCanceledException)
				{
					// Superseded by a newer refresh.
				}
				catch(Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Gipper Project Window failed to list solution files: {ex}");
				}
			});
		}

		public void Dispose()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(_isDisposed)
				return;
			_isDisposed = true;

			_refreshCancellation?.Cancel();
			if(_solution != null && _solutionEventsCookie != 0)
				_solution.UnadviseSolutionEvents(_solutionEventsCookie);
			if(_trackProjectDocuments != null && _trackProjectDocumentsCookie != 0)
				_trackProjectDocuments.UnadviseTrackProjectDocumentsEvents(_trackProjectDocumentsCookie);
		}
		#endregion

		#region private methods
		private async Task RefreshAsync(CancellationToken cancellationToken)
		{
			await _joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

			string rootDirectory = null;
			var paths = new List<string>();
			if(_solution != null && ErrorHandler.Succeeded(_solution.GetSolutionInfo(out rootDirectory, out _, out _)) && !string.IsNullOrEmpty(rootDirectory))
			{
				foreach(IVsHierarchy hierarchy in GetLoadedHierarchies())
					await CollectFilePathsAsync(hierarchy, paths, cancellationToken);
			}

			// Disk checks and per-file preparation are off the UI thread.
			await TaskScheduler.Default;
			string root = rootDirectory;
			IReadOnlyList<SolutionFile> files = GetExistingFilesWithDiskCasing(paths)
				.Select(path => new SolutionFile(path, root))
				.ToArray();

			await _joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			_files = files;
			FilesChanged?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>
		/// Keeps the paths that are files on disk, once each, with file names cased as on disk (a project system may
		/// report them lowercased). Lists each directory once rather than probing every file.
		/// </summary>
		private static IEnumerable<string> GetExistingFilesWithDiskCasing(IEnumerable<string> paths)
		{
			var directories = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach(string path in paths)
			{
				if(!Path.IsPathRooted(path) || !seen.Add(path))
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
							filesByName[Path.GetFileName(file)] = file;
					}
					catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
					{
						// Missing or unreadable directory: its files are left out.
					}
					directories.Add(directory, filesByName);
				}

				if(filesByName.TryGetValue(Path.GetFileName(path), out string diskPath))
					yield return Path.Combine(directory, Path.GetFileName(diskPath));
			}
		}

		private IEnumerable<IVsHierarchy> GetLoadedHierarchies()
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			// Includes nested projects and solution folders (whose items are the solution items).
			Guid ignored = Guid.Empty;
			if(ErrorHandler.Failed(_solution.GetProjectEnum((uint) __VSENUMPROJFLAGS.EPF_LOADEDINSOLUTION, ref ignored, out IEnumHierarchies enumerator)) || enumerator == null)
				yield break;

			var buffer = new IVsHierarchy[1];
			while(enumerator.Next(1, buffer, out uint fetched) == VSConstants.S_OK && fetched == 1)
				yield return buffer[0];
		}

		private async Task CollectFilePathsAsync(IVsHierarchy hierarchy, List<string> paths, CancellationToken cancellationToken)
		{
			await _joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

			var pending = new Stack<uint>();
			pending.Push(GetFirstChild(hierarchy, VSConstants.VSITEMID_ROOT));
			int visited = 0;

			while(pending.Count > 0)
			{
				uint itemId = pending.Pop();
				if(itemId == VSConstants.VSITEMID_NIL)
					continue;

				pending.Push(GetNextSibling(hierarchy, itemId));

				if(++visited % ItemsPerSlice == 0)
				{
					// Let Visual Studio process input; resume on the UI thread afterwards.
					await _joinableTaskFactory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken);
				}

				// Nested projects are enumerated on their own; skipping them here avoids listing their files twice.
				if(IsNestedHierarchy(hierarchy, itemId) || IsFlagSet(hierarchy, itemId, (int) __VSHPROPID.VSHPROPID_IsNonMemberItem)
					|| IsFlagSet(hierarchy, itemId, (int) __VSHPROPID.VSHPROPID_IsHiddenItem))
				{
					continue;
				}

				// Folders and items with dependents (e.g. Form.Designer.cs under Form.cs) have children.
				pending.Push(GetFirstChild(hierarchy, itemId));

				// Files have their full path as document moniker; folders, references and other virtual nodes either
				// do not, or are weeded out later because they are not files on disk.
				string name = GetDocumentPath(hierarchy, itemId);
				if(!string.IsNullOrEmpty(name) && name[name.Length - 1] != '\\' && name[name.Length - 1] != '/')
					paths.Add(name);
			}
		}

		private static string GetDocumentPath(IVsHierarchy hierarchy, uint itemId)
		{
			ThreadHelper.ThrowIfNotOnUIThread();

			// Prefer the project's document moniker: the canonical name is lowercased by some project systems (the
			// SDK-style one among them), and the word humps that matching relies on need the real casing.
			if(hierarchy is IVsProject project && ErrorHandler.Succeeded(project.GetMkDocument(itemId, out string document)) && !string.IsNullOrEmpty(document))
				return document;

			return ErrorHandler.Succeeded(hierarchy.GetCanonicalName(itemId, out string canonicalName)) ? canonicalName : null;
		}

		private static uint GetFirstChild(IVsHierarchy hierarchy, uint itemId)
		{
			return GetItemIdProperty(hierarchy, itemId, (int) __VSHPROPID.VSHPROPID_FirstChild);
		}

		private static uint GetNextSibling(IVsHierarchy hierarchy, uint itemId)
		{
			return GetItemIdProperty(hierarchy, itemId, (int) __VSHPROPID.VSHPROPID_NextSibling);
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

		private static bool IsNestedHierarchy(IVsHierarchy hierarchy, uint itemId)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			Guid hierarchyGuid = typeof(IVsHierarchy).GUID;
			int hr = hierarchy.GetNestedHierarchy(itemId, ref hierarchyGuid, out IntPtr nested, out _);
			if(nested != IntPtr.Zero)
				System.Runtime.InteropServices.Marshal.Release(nested);
			return hr == VSConstants.S_OK && nested != IntPtr.Zero;
		}

		private int OnChanged()
		{
			RequestRefresh(EventRefreshDelay);
			return VSConstants.S_OK;
		}
		#endregion

		#region IVsSolutionEvents
		int IVsSolutionEvents.OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded) => OnChanged();
		int IVsSolutionEvents.OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel) => VSConstants.S_OK;
		int IVsSolutionEvents.OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved) => OnChanged();
		int IVsSolutionEvents.OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy) => OnChanged();
		int IVsSolutionEvents.OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel) => VSConstants.S_OK;
		int IVsSolutionEvents.OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy) => OnChanged();
		int IVsSolutionEvents.OnAfterOpenSolution(object pUnkReserved, int fNewSolution) => OnChanged();
		int IVsSolutionEvents.OnQueryCloseSolution(object pUnkReserved, ref int pfCancel) => VSConstants.S_OK;
		int IVsSolutionEvents.OnBeforeCloseSolution(object pUnkReserved) => VSConstants.S_OK;
		int IVsSolutionEvents.OnAfterCloseSolution(object pUnkReserved) => OnChanged();
		#endregion

		#region IVsTrackProjectDocumentsEvents2
		int IVsTrackProjectDocumentsEvents2.OnAfterAddFilesEx(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDFILEFLAGS[] rgFlags) => OnChanged();
		int IVsTrackProjectDocumentsEvents2.OnAfterAddDirectoriesEx(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDDIRECTORYFLAGS[] rgFlags) => OnChanged();
		int IVsTrackProjectDocumentsEvents2.OnAfterRemoveFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEFILEFLAGS[] rgFlags) => OnChanged();
		int IVsTrackProjectDocumentsEvents2.OnAfterRemoveDirectories(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEDIRECTORYFLAGS[] rgFlags) => OnChanged();
		int IVsTrackProjectDocumentsEvents2.OnAfterRenameFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEFILEFLAGS[] rgFlags) => OnChanged();
		int IVsTrackProjectDocumentsEvents2.OnAfterRenameDirectories(int cProjects, int cDirs, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEDIRECTORYFLAGS[] rgFlags) => OnChanged();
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
