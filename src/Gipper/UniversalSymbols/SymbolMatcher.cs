using System;
using System.Collections.Generic;
using System.Linq;

using Gipper.FilterWindow;

namespace Gipper.UniversalSymbols
{
	/// <summary>
	/// Matches Universal Symbols queries against symbols, with the same humps as the Project Window:
	/// <list type="bullet">
	/// <item>The query is split at spaces into terms, and every term must match (AND).</item>
	/// <item>The first term matches the symbol name by humps (<c>bh</c> and <c>butha</c> match
	/// <c>ButtonHandler</c>). Later terms match the name or, failing that, the symbol's place (its containing type or
	/// file), so <c>clicked button</c> finds <c>Clicked</c> in <c>Button</c>.</item>
	/// <item>Case-insensitive.</item>
	/// </list>
	/// Results rank by words skipped (a term matched in the place counts extra), then exact names, then types
	/// before members, then shorter names, then alphabetically. An empty query lists every symbol alphabetically.
	/// </summary>
	public static class SymbolMatcher
	{
		#region fields
		// A term that only matched the place ranks below one that matched the name.
		private const int PlaceMatchPenalty = 2;
		#endregion

		#region methods
		public static IReadOnlyList<SymbolMatch> Match(string query, IEnumerable<SymbolEntry> symbols)
		{
			string[] terms = SplitQuery(query);
			var matches = new List<SymbolMatch>();
			foreach(SymbolEntry symbol in symbols)
			{
				SymbolMatch match = MatchSymbol(terms, symbol);
				if(match != null)
					matches.Add(match);
			}

			matches.Sort(terms.Length == 0 ? (Comparison<SymbolMatch>) CompareAlphabetically : CompareMatches);
			return matches;
		}

		/// <summary>Matches one symbol, returning null when it does not match.</summary>
		public static SymbolMatch MatchSymbol(string query, SymbolEntry symbol)
		{
			return MatchSymbol(SplitQuery(query), symbol);
		}
		#endregion

		#region private methods
		private static string[] SplitQuery(string query)
		{
			return (query ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
		}

		private static SymbolMatch MatchSymbol(string[] terms, SymbolEntry symbol)
		{
			if(terms.Length == 0)
				return new SymbolMatch(symbol, new int[0], new int[0], 0, false);

			var nameHighlights = new SortedSet<int>();
			SortedSet<int> detailHighlights = null;
			int cost = 0;

			for(int t = 0; t < terms.Length; ++t)
			{
				HumpResult name = HumpMatcher.Match(terms[t], symbol.Name, symbol.NameWordStarts);
				if(name != null)
				{
					cost += name.SkippedWords;
					nameHighlights.UnionWith(name.Positions);
					continue;
				}

				if(t == 0)
					return null; // the first term names the symbol

				HumpResult place = HumpMatcher.Match(terms[t], symbol.Detail, symbol.DetailWordStarts);
				if(place == null)
					return null;

				cost += place.SkippedWords + PlaceMatchPenalty;
				(detailHighlights ?? (detailHighlights = new SortedSet<int>())).UnionWith(place.Positions);
			}

			bool isExact = terms.Length == 1 && string.Equals(terms[0], symbol.Name, StringComparison.OrdinalIgnoreCase);
			return new SymbolMatch(symbol, nameHighlights.ToArray(), detailHighlights?.ToArray() ?? new int[0], cost, isExact);
		}

		private static int CompareMatches(SymbolMatch a, SymbolMatch b)
		{
			int result = a.Cost.CompareTo(b.Cost);
			if(result != 0)
				return result;

			result = b.IsExact.CompareTo(a.IsExact);
			if(result != 0)
				return result;

			result = b.Symbol.IsType.CompareTo(a.Symbol.IsType);
			if(result != 0)
				return result;

			result = a.Symbol.Name.Length.CompareTo(b.Symbol.Name.Length);
			if(result != 0)
				return result;

			return CompareAlphabetically(a, b);
		}

		private static int CompareAlphabetically(SymbolMatch a, SymbolMatch b)
		{
			int result = string.Compare(a.Symbol.Name, b.Symbol.Name, StringComparison.OrdinalIgnoreCase);
			if(result != 0)
				return result;

			result = string.Compare(a.Symbol.Detail, b.Symbol.Detail, StringComparison.OrdinalIgnoreCase);
			if(result != 0)
				return result;

			return string.Compare(a.Symbol.Kind, b.Symbol.Kind, StringComparison.Ordinal);
		}
		#endregion
	}

	/// <summary>A symbol that matched a query, with the character positions to highlight.</summary>
	public sealed class SymbolMatch : IListEntry
	{
		#region constructors
		public SymbolMatch(SymbolEntry symbol, IReadOnlyList<int> nameHighlights, IReadOnlyList<int> detailHighlights, int cost, bool isExact)
		{
			IsExact = isExact;
			Symbol = symbol;
			NameHighlights = nameHighlights;
			DetailHighlights = detailHighlights;
			Cost = cost;
		}
		#endregion

		#region properties
		public SymbolEntry Symbol { get; }
		public IReadOnlyList<int> NameHighlights { get; }
		public IReadOnlyList<int> DetailHighlights { get; }

		/// <summary>Words passed over by the match, plus penalties; lower ranks higher.</summary>
		public int Cost { get; }

		/// <summary>Whether the query is exactly the name.</summary>
		public bool IsExact { get; }
		#endregion

		#region IListEntry
		public string Name => Symbol.Name;
		public string Detail => Symbol.Detail;
		public string ToolTip => Symbol.Kind + " " + Symbol.Name + (Symbol.Description.Length > 0 ? "\n" + Symbol.Description : string.Empty);
		public object Icon => Symbol.Icon;
		public int Indent => 0;
		#endregion

		#region object methods
		public override string ToString()
		{
			return Symbol.ToString();
		}
		#endregion
	}
}
