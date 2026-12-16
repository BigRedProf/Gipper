using System;
using System.Collections.Generic;
using System.Linq;

using Gipper.FilterWindow;

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Gipper.ProjectWindow
{
	/// <summary>The Project Window's list: the solution's files, matched by <see cref="FileMatcher"/>.</summary>
	internal sealed class ProjectWindowModel : IFilterModel
	{
		#region fields
		private static readonly char[] PathSeparators = { '/', '\\' };

		private readonly SolutionFileIndex _index;
		#endregion

		#region constructors
		public ProjectWindowModel(SolutionFileIndex index)
		{
			_index = index;
			_index.FilesChanged += (sender, e) => SnapshotChanged?.Invoke(this, EventArgs.Empty);
			_index.IsListingChanged += (sender, e) => IsListingChanged?.Invoke(this, EventArgs.Empty);
		}
		#endregion

		#region IFilterModel
		public object Snapshot => _index.Files;
		public int Count => _index.Files.Count;
		public event EventHandler SnapshotChanged;
		public bool IsListing => _index.IsListing;
		public event EventHandler IsListingChanged;
		public string ItemNoun => "files";

		public string StatusDetail => _index.LastFullListingTime > TimeSpan.Zero
			? $"last full listing took {_index.LastFullListingTime.TotalSeconds:N1} s"
			: null;

		public IReadOnlyList<IListEntry> Match(string query, object snapshot, IReadOnlyList<IListEntry> refineFrom)
		{
			IEnumerable<SolutionFile> files = refineFrom != null
				? refineFrom.Cast<FileMatch>().Select(match => match.File)
				: (IReadOnlyList<SolutionFile>) snapshot;
			return FileMatcher.Match(query, files);
		}

		// Adding characters only narrows, unless they add a path separator, which widens a term to directories.
		public bool CanRefine(string previousQuery, string query)
		{
			return query.StartsWith(previousQuery, StringComparison.Ordinal)
				&& query.IndexOfAny(PathSeparators, previousQuery.Length) < 0;
		}

		public string GetKey(IListEntry entry) => ((FileMatch) entry).File.FullPath.ToUpperInvariant();

		public string Open(IListEntry entry, bool stayHere)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			SolutionFile file = ((FileMatch) entry).File;
			try
			{
				VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, file.FullPath, Guid.Empty,
					out _, out _, out IVsWindowFrame documentFrame);
				if(documentFrame != null)
					ErrorHandler.ThrowOnFailure(stayHere ? documentFrame.ShowNoActivate() : documentFrame.Show());
				return null;
			}
			catch(Exception ex)
			{
				return $"Could not open {file.FileName}: {ex.Message}";
			}
		}

		public void OnQueryChanged(string query)
		{
		}

		// No entry follows the editor here.
		public string CurrentKey => null;
		public event EventHandler CurrentKeyChanged { add { } remove { } }
		#endregion
	}
}
