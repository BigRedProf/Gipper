using System.Linq;
using Gipper.UniversalSymbols;
using Xunit;

namespace Gipper.Tests.UniversalSymbols
{
	public class SymbolMatcherTests
	{
		private static SymbolEntry Member(string name, string container, string kind = "Method")
		{
			return new SymbolEntry(name, kind, $"in {container} (project Core)", null, null);
		}

		private static SymbolEntry Type(string name, string kind = "Class")
		{
			return new SymbolEntry(name, kind, $"{name}.cs - Core", null, null);
		}

		[Theory]
		[InlineData("bh")]
		[InlineData("butha")]
		[InlineData("buttonhandler")]
		[InlineData("handler")]
		[InlineData("BH")]
		public void Name_MatchesByHumps(string query)
		{
			Assert.NotNull(SymbolMatcher.MatchSymbol(query, Type("ButtonHandler")));
		}

		[Theory]
		[InlineData("uttonh")]   // starts mid-word
		[InlineData("hb")]       // humps go forward only
		public void Name_DoesNotMatch(string query)
		{
			Assert.Null(SymbolMatcher.MatchSymbol(query, Type("ButtonHandler")));
		}

		[Fact]
		public void LaterTerms_MayMatchThePlace()
		{
			SymbolMatch match = SymbolMatcher.MatchSymbol("clicked button", Member("Clicked", "Button"));
			Assert.NotNull(match);
			Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, match.NameHighlights);
			Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, match.DetailHighlights);
		}

		[Fact]
		public void FirstTerm_MustMatchTheName()
		{
			Assert.Null(SymbolMatcher.MatchSymbol("button clicked", Member("Clicked", "Button")));
		}

		[Fact]
		public void Ranking_PrefersFewerSkippedWordsThenTypesThenShorterNames()
		{
			var symbols = new[]
			{
				Member("RadioButtonHandler", "Registry"),
				Member("ButtonHandler", "Registry"),
				Type("ButtonHandler"),
				Type("ButtonHandlerTests"),
			};

			string[] ranked = SymbolMatcher.Match("buttonhandler", symbols).Select(m => m.Symbol.Kind + " " + m.Symbol.Name).ToArray();

			Assert.Equal(new[] { "Class ButtonHandler", "Method ButtonHandler", "Class ButtonHandlerTests", "Method RadioButtonHandler" }, ranked);
		}

		[Fact]
		public void EmptyQuery_ListsAllAlphabetically()
		{
			var symbols = new[] { Type("Zebra"), Type("apple"), Member("Mango", "Fruit") };
			Assert.Equal(new[] { "apple", "Mango", "Zebra" }, SymbolMatcher.Match("", symbols).Select(m => m.Symbol.Name).ToArray());
		}
	}
}
