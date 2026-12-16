using System;
using System.Collections.Generic;
using System.Linq;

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
	public sealed class FileMatch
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

		#region object methods
		public override string ToString()
		{
			return File.ToString();
		}
		#endregion
	}

	internal sealed class HumpResult
	{
		public HumpResult(int skippedWords, int[] positions)
		{
			SkippedWords = skippedWords;
			Positions = positions;
		}

		public int SkippedWords { get; }
		public int[] Positions { get; }
	}

	/// <summary>
	/// Finds the best hump match of one term in one name: the match that skips the fewest words, and among those
	/// the earliest. Memoized over (term index, text position), so it stays cheap even for repetitive names.
	/// </summary>
	internal static class HumpMatcher
	{
		#region methods
		public static HumpResult Match(string term, string text, int[] wordStarts)
		{
			if(term.Length == 0)
				return new HumpResult(0, new int[0]);
			if(wordStarts.Length == 0 || term.Length > text.Length)
				return null;

			// wordOf[p] is the index of the word containing text position p (separators belong to the word before).
			var wordOf = new int[text.Length];
			for(int p = 0, w = -1; p < text.Length; ++p)
			{
				if(w + 1 < wordStarts.Length && wordStarts[w + 1] == p)
					++w;
				wordOf[p] = w;
			}

			var memo = new Step[term.Length + 1, text.Length + 1];
			Step best = Solve(term, text, wordStarts, wordOf, memo, 0, -1);
			if(best == null)
				return null;

			var positions = new int[term.Length];
			Step step = best;
			int position = -1;
			for(int t = 0; t < term.Length; ++t)
			{
				position = step.NextPosition;
				positions[t] = position;
				step = memo[t + 1, position + 1];
			}
			return new HumpResult(best.Cost, positions);
		}
		#endregion

		#region private methods
		// Best way to match term[t..] given term[t - 1] matched at text position p (p == -1 before the start).
		// Returns null when impossible. A step's cost counts the words skipped from here to the end.
		private static Step Solve(string term, string text, int[] wordStarts, int[] wordOf, Step[,] memo, int t, int p)
		{
			if(t == term.Length)
				return Step.Done;

			Step cached = memo[t, p + 1];
			if(cached != null)
				return cached == Step.Impossible ? null : cached;

			Step best = null;
			int currentWord = p < 0 ? -1 : wordOf[p];

			// Continue with the very next character.
			if(p >= 0 && p + 1 < text.Length && CharsEqual(text[p + 1], term[t]))
			{
				Step rest = Solve(term, text, wordStarts, wordOf, memo, t + 1, p + 1);
				if(rest != null)
					best = new Step(p + 1, rest.Cost);
			}

			// Or jump to the start of a later word, paying for every word passed over.
			foreach(int start in wordStarts)
			{
				// Only words after p; a word starting right at p + 1 was already covered by "continue" above.
				if(start <= p || (p >= 0 && start == p + 1))
					continue;
				if(!CharsEqual(text[start], term[t]))
					continue;

				int skipped = wordOf[start] - currentWord - 1;
				if(best != null && skipped >= best.Cost)
					break; // later words only skip more

				Step rest = Solve(term, text, wordStarts, wordOf, memo, t + 1, start);
				if(rest != null && (best == null || skipped + rest.Cost < best.Cost))
					best = new Step(start, skipped + rest.Cost);
			}

			memo[t, p + 1] = best ?? Step.Impossible;
			return best;
		}

		private static bool CharsEqual(char a, char b)
		{
			return a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
		}
		#endregion

		#region nested types
		private sealed class Step
		{
			public static readonly Step Done = new Step(-1, 0);
			public static readonly Step Impossible = new Step(-1, int.MaxValue);

			public Step(int nextPosition, int cost)
			{
				NextPosition = nextPosition;
				Cost = cost;
			}

			public int NextPosition { get; }
			public int Cost { get; }
		}
		#endregion
	}
}
