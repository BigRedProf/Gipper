using System;
using System.Collections.Generic;
using System.Linq;

using Gipper.FilterWindow;

namespace Gipper.FileSymbols
{
	/// <summary>
	/// Matches File Symbols queries, with the same humps as the other filter windows:
	/// <list type="bullet">
	/// <item>The query is split at spaces into terms, and every term must match (AND).</item>
	/// <item>The first term matches the symbol name by humps (<c>oc</c> matches <c>OnClick</c>). Later terms match the
	/// name or, failing that, the detail (parameter or property types), so <c>on string</c> finds an overload taking a
	/// string.</item>
	/// <item>Case-insensitive.</item>
	/// </list>
	/// Results rank by words skipped (a term matched in the detail counts extra), then exact names, then position in
	/// the file. An empty query lists every symbol in file order, indented by nesting.
	/// </summary>
	public static class FileSymbolMatcher
	{
		#region fields
		private const int DetailMatchPenalty = 2;
		#endregion

		#region methods
		public static IReadOnlyList<FileSymbolMatch> Match(string query, IEnumerable<FileSymbol> symbols)
		{
			string[] terms = (query ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			var matches = new List<FileSymbolMatch>();
			int order = 0;
			foreach(FileSymbol symbol in symbols)
			{
				FileSymbolMatch match = MatchSymbol(terms, symbol, order++);
				if(match != null)
					matches.Add(match);
			}

			if(terms.Length > 0)
				matches.Sort(CompareMatches);
			return matches;
		}
		#endregion

		#region private methods
		private static FileSymbolMatch MatchSymbol(string[] terms, FileSymbol symbol, int order)
		{
			if(terms.Length == 0)
				return new FileSymbolMatch(symbol, new int[0], new int[0], 0, false, order, symbol.Depth);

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

				HumpResult detail = HumpMatcher.Match(terms[t], symbol.Detail, symbol.DetailWordStarts);
				if(detail == null)
					return null;

				cost += detail.SkippedWords + DetailMatchPenalty;
				(detailHighlights ?? (detailHighlights = new SortedSet<int>())).UnionWith(detail.Positions);
			}

			bool isExact = terms.Length == 1 && string.Equals(terms[0], symbol.Name, StringComparison.OrdinalIgnoreCase);
			return new FileSymbolMatch(symbol, nameHighlights.ToArray(), detailHighlights?.ToArray() ?? new int[0], cost, isExact, order, 0);
		}

		private static int CompareMatches(FileSymbolMatch a, FileSymbolMatch b)
		{
			int result = a.Cost.CompareTo(b.Cost);
			if(result != 0)
				return result;

			result = b.IsExact.CompareTo(a.IsExact);
			if(result != 0)
				return result;

			return a.Order.CompareTo(b.Order);
		}
		#endregion
	}

	/// <summary>A file symbol that matched a query, with the character positions to highlight.</summary>
	public sealed class FileSymbolMatch : IListEntry
	{
		#region constructors
		public FileSymbolMatch(FileSymbol symbol, IReadOnlyList<int> nameHighlights, IReadOnlyList<int> detailHighlights,
			int cost, bool isExact, int order, int indent)
		{
			Symbol = symbol;
			NameHighlights = nameHighlights;
			DetailHighlights = detailHighlights;
			Cost = cost;
			IsExact = isExact;
			Order = order;
			Indent = indent;
		}
		#endregion

		#region properties
		public FileSymbol Symbol { get; }
		public int Cost { get; }
		public bool IsExact { get; }

		/// <summary>Position in the file's list of symbols.</summary>
		public int Order { get; }
		#endregion

		#region IListEntry
		public string Name => Symbol.Name;
		public IReadOnlyList<int> NameHighlights { get; }
		public string Detail => Symbol.Detail;
		public IReadOnlyList<int> DetailHighlights { get; }
		public string ToolTip => Symbol.Description.Length > 0 ? Symbol.Description : Symbol.ToString();
		public object Icon => Symbol.Icon;
		public int Indent { get; }
		#endregion

		#region object methods
		public override string ToString()
		{
			return Symbol.ToString();
		}
		#endregion
	}
}
