using System.Linq;
using Gipper.FileSymbols;
using Xunit;

namespace Gipper.Tests.FileSymbols
{
	public class FileSymbolMatcherTests
	{
		private static readonly FileSymbol[] Symbols =
		{
			new FileSymbol("Button", "Class", "Public", "", "", 0, 0, 100, 0, ""),
			new FileSymbol("OnClick", "Method", "Public", "()", "Button", 1, 10, 20, 10, ""),
			new FileSymbol("OnClick", "Method", "Public", "(string)", "Button", 1, 21, 30, 21, ""),
			new FileSymbol("Count", "Property", "Public", "int", "Button", 1, 31, 40, 31, ""),
			new FileSymbol("ClickCount", "Property", "Public", "int", "Button", 1, 41, 50, 41, ""),
		};

		[Fact]
		public void EmptyQuery_ListsEverythingInFileOrder_Indented()
		{
			var matches = FileSymbolMatcher.Match("", Symbols);
			Assert.Equal(new[] { "Button", "OnClick", "OnClick", "Count", "ClickCount" }, matches.Select(m => m.Name));
			Assert.Equal(new[] { 0, 1, 1, 1, 1 }, matches.Select(m => m.Indent));
		}

		[Fact]
		public void Query_RanksByMatchQuality_ThenFileOrder()
		{
			var matches = FileSymbolMatcher.Match("count", Symbols);
			Assert.Equal(new[] { "Count", "ClickCount" }, matches.Select(m => m.Name));
			Assert.All(matches, m => Assert.Equal(0, m.Indent));
		}

		[Fact]
		public void Query_MatchesByHumps()
		{
			Assert.Equal(new[] { "OnClick", "OnClick" }, FileSymbolMatcher.Match("oc", Symbols).Select(m => m.Name));
		}

		[Fact]
		public void LaterTerms_MatchTheDetail()
		{
			var match = Assert.Single(FileSymbolMatcher.Match("oc string", Symbols));
			Assert.Equal("(string)", match.Detail);
			Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, match.DetailHighlights);
		}

		[Fact]
		public void Keys_TellOverloadsApart()
		{
			Assert.NotEqual(Symbols[1].Key, Symbols[2].Key);
		}
	}
}
