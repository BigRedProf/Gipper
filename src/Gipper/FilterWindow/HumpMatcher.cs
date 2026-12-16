using System;

namespace Gipper.FilterWindow
{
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
			if(!CanMatch(term, text, wordStarts))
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
		/// <summary>
		/// A cheap test that rules out most names before the full search: the term's first character must start a
		/// word, and all its characters must appear in order.
		/// </summary>
		private static bool CanMatch(string term, string text, int[] wordStarts)
		{
			bool firstStartsWord = false;
			foreach(int start in wordStarts)
			{
				if(CharsEqual(text[start], term[0]))
				{
					firstStartsWord = true;
					break;
				}
			}
			if(!firstStartsWord)
				return false;

			int t = 0;
			for(int p = 0; p < text.Length && t < term.Length; ++p)
			{
				if(CharsEqual(text[p], term[t]))
					++t;
			}
			return t == term.Length;
		}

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
