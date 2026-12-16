using System;
using System.Collections.Generic;
using System.Linq;

using Gipper.FilterWindow;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// Matches Project Window queries against solution files. Predictable rather than fuzzy:
	/// <list type="bullet">
	/// <item>The query is split at spaces into terms, and every term must match (AND).</item>
	/// <item>A term matches the file name by "humps": it starts at the start of a word and continues either with the
	/// next character or by jumping to the start of a later word. <c>tagb</c>, <c>taggerba</c> and <c>gtb</c> all
	/// match <c>GipperTaggerBase.cs</c>; <c>agger</c> does not, because it starts mid-word.</item>
	/// <item>A term containing <c>/</c> or <c>\</c> matches the path instead: each part must match, in order, a
	/// directory name or the file name. <c>find/form</c> matches <c>Find\FindForm.cs</c>.</item>
	/// <item>Case-insensitive.</item>
	/// </list>
	/// Results are ranked by how many words the match skipped (words before the match count too, so names that
	/// start with the query come first), then by shorter path, then alphabetically. An empty query lists every file
	/// alphabetically.
	/// </summary>
	public static class FileMatcher
	{
		#region methods
		public static IReadOnlyList<FileMatch> Match(string query, IEnumerable<SolutionFile> files)
		{
			string[] terms = SplitQuery(query);
			var segmentCache = new SegmentCache();

			var matches = new List<FileMatch>();
			foreach(SolutionFile file in files)
			{
				FileMatch match = MatchFile(terms, file, segmentCache);
				if(match != null)
					matches.Add(match);
			}

			// With no query, rank would only reflect path length; an alphabetical list is easier to scan.
			matches.Sort(terms.Length == 0 ? (Comparison<FileMatch>) CompareAlphabetically : CompareMatches);
			return matches;
		}

		/// <summary>Matches one file, returning null when it does not match.</summary>
		public static FileMatch MatchFile(string query, SolutionFile file)
		{
			return MatchFile(SplitQuery(query), file, new SegmentCache());
		}
		#endregion

		#region private methods
		private static string[] SplitQuery(string query)
		{
			return (query ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
		}

		private static FileMatch MatchFile(string[] terms, SolutionFile file, SegmentCache segmentCache)
		{
			var nameHighlights = new SortedSet<int>();
			var directoryHighlights = new SortedSet<int>();
			int skippedWords = 0;

			foreach(string term in terms)
			{
				bool matched = term.IndexOf('/') >= 0 || term.IndexOf('\\') >= 0
					? TryMatchPathTerm(term, file, segmentCache, nameHighlights, directoryHighlights, ref skippedWords)
					: TryMatchNameTerm(term, file.FileName, file.FileNameWordStarts, 0, nameHighlights, ref skippedWords);

				if(!matched)
					return null;
			}

			return new FileMatch(file, nameHighlights.ToArray(), directoryHighlights.ToArray(), skippedWords);
		}

		private static bool TryMatchNameTerm(
			string term, string text, int[] wordStarts, int highlightOffset,
			ISet<int> highlights, ref int skippedWords)
		{
			return TryAddResult(HumpMatcher.Match(term, text, wordStarts), highlightOffset, highlights, ref skippedWords);
		}

		private static bool TryAddResult(HumpResult result, int highlightOffset, ISet<int> highlights, ref int skippedWords)
		{
			if(result == null)
				return false;

			skippedWords += result.SkippedWords;
			foreach(int position in result.Positions)
				highlights.Add(position + highlightOffset);
			return true;
		}

		private static bool TryMatchPathTerm(
			string term, SolutionFile file, SegmentCache segmentCache, ISet<int> nameHighlights, ISet<int> directoryHighlights,
			ref int skippedWords)
		{
			string[] parts = term.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
			IReadOnlyList<SolutionFile.Segment> segments = file.DirectorySegments;

			// Each part takes the earliest matching segment after the previous part's, which leaves the most room
			// for the parts that follow. Index segments.Count stands for the file name.
			int nextSegment = 0;
			foreach(string part in parts)
			{
				bool matched = false;
				for(int i = nextSegment; i <= segments.Count && !matched; ++i)
				{
					matched = i < segments.Count
						? TryAddResult(segmentCache.Match(part, segments[i]), segments[i].Offset, directoryHighlights, ref skippedWords)
						: TryMatchNameTerm(part, file.FileName, file.FileNameWordStarts, 0, nameHighlights, ref skippedWords);

					if(matched)
						nextSegment = i + 1;
				}

				if(!matched)
					return false;
			}
			return true;
		}

		private static int CompareMatches(FileMatch a, FileMatch b)
		{
			int result = a.SkippedWords.CompareTo(b.SkippedWords);
			if(result != 0)
				return result;

			result = (a.File.Directory.Length + a.File.FileName.Length).CompareTo(b.File.Directory.Length + b.File.FileName.Length);
			if(result != 0)
				return result;

			return CompareAlphabetically(a, b);
		}

		private static int CompareAlphabetically(FileMatch a, FileMatch b)
		{
			int result = string.Compare(a.File.FileName, b.File.FileName, StringComparison.OrdinalIgnoreCase);
			if(result != 0)
				return result;

			return string.Compare(a.File.Directory, b.File.Directory, StringComparison.OrdinalIgnoreCase);
		}
		#endregion
	}

	/// <summary>
	/// Hump results for directory names during one <see cref="FileMatcher.Match"/>. Thousands of files share a few
	/// hundred directory names, so path terms match each name once rather than once per file.
	/// </summary>
	internal sealed class SegmentCache
	{
		private readonly Dictionary<string, Dictionary<string, HumpResult>> _byPart = new Dictionary<string, Dictionary<string, HumpResult>>();

		public HumpResult Match(string part, SolutionFile.Segment segment)
		{
			if(!_byPart.TryGetValue(part, out Dictionary<string, HumpResult> bySegment))
			{
				bySegment = new Dictionary<string, HumpResult>(StringComparer.Ordinal);
				_byPart.Add(part, bySegment);
			}

			if(!bySegment.TryGetValue(segment.Text, out HumpResult result))
			{
				result = HumpMatcher.Match(part, segment.Text, segment.WordStarts);
				bySegment.Add(segment.Text, result);
			}
			return result;
		}
	}

	/// <summary>A file that matched a query, with the character positions to highlight.</summary>
	public sealed class FileMatch : IListEntry
	{
		#region constructors
		public FileMatch(SolutionFile file, IReadOnlyList<int> fileNameHighlights, IReadOnlyList<int> directoryHighlights, int skippedWords)
		{
			File = file;
			FileNameHighlights = fileNameHighlights;
			DirectoryHighlights = directoryHighlights;
			SkippedWords = skippedWords;
		}
		#endregion

		#region properties
		public SolutionFile File { get; }

		/// <summary>Sorted indexes into <see cref="SolutionFile.FileName"/> of the matched characters.</summary>
		public IReadOnlyList<int> FileNameHighlights { get; }

		/// <summary>Sorted indexes into <see cref="SolutionFile.Directory"/> of the matched characters.</summary>
		public IReadOnlyList<int> DirectoryHighlights { get; }

		/// <summary>Words passed over by the match; lower ranks higher.</summary>
		public int SkippedWords { get; }
		#endregion

		#region IListEntry
		string IListEntry.Name => File.FileName;
		IReadOnlyList<int> IListEntry.NameHighlights => FileNameHighlights;
		string IListEntry.Detail => File.Directory;
		IReadOnlyList<int> IListEntry.DetailHighlights => DirectoryHighlights;
		string IListEntry.ToolTip => File.FullPath;
		object IListEntry.Icon => null;
		int IListEntry.Indent => 0;
		#endregion

		#region object methods
		public override string ToString()
		{
			return File.ToString();
		}
		#endregion
	}
}
