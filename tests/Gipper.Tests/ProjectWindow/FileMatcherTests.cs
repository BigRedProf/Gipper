using System.Linq;
using Gipper.ProjectWindow;
using Xunit;

namespace Gipper.Tests.ProjectWindow
{
	public class FileMatcherTests
	{
		private const string Root = @"C:\repo";

		private static SolutionFile File(string relativePath)
		{
			return new SolutionFile(Root + @"\" + relativePath, Root);
		}

		[Theory]
		[InlineData("tagb")]
		[InlineData("taggerba")]
		[InlineData("gtb")]
		[InlineData("TAGB")]
		[InlineData("base")]
		[InlineData("tag base")]
		[InlineData("base.cs")]
		[InlineData("cs")]
		[InlineData("")]
		public void MatchFile_Matches(string query)
		{
			Assert.NotNull(FileMatcher.MatchFile(query, File(@"src\Taggers\GipperTaggerBase.cs")));
		}

		[Theory]
		[InlineData("sty")]
		[InlineData("hel")]
		[InlineData("HEL")]
		[InlineData("help")]
		public void MatchFile_MatchesEachPascalCaseWord(string query)
		{
			Assert.NotNull(FileMatcher.MatchFile(query, File(@"src\Gipper\Helpers\StyleHelper.cs")));
		}

		[Theory]
		[InlineData("agger")]       // starts mid-word
		[InlineData("tagx")]
		[InlineData("tag xyz")]     // every term must match
		[InlineData("basetag")]     // humps go forward only
		public void MatchFile_DoesNotMatch(string query)
		{
			Assert.Null(FileMatcher.MatchFile(query, File(@"src\Taggers\GipperTaggerBase.cs")));
		}

		[Fact]
		public void MatchFile_HighlightsMatchedCharacters()
		{
			FileMatch match = FileMatcher.MatchFile("tagb", File(@"src\GipperTaggerBase.cs"));

			Assert.Equal(new[] { 6, 7, 8, 12 }, match.FileNameHighlights);
			Assert.Empty(match.DirectoryHighlights);
		}

		[Fact]
		public void MatchFile_PrefersContiguousMatchWithinAWord()
		{
			// "form" cannot use the F of "Find" (no word continues with "orm"), so it matches "Form", skipping "Find".
			FileMatch match = FileMatcher.MatchFile("form", File(@"Find\FindForm.cs"));

			Assert.Equal(new[] { 4, 5, 6, 7 }, match.FileNameHighlights);
			Assert.Equal(1, match.SkippedWords);
		}

		[Fact]
		public void MatchFile_PathTermMatchesDirectoriesThenName()
		{
			FileMatch match = FileMatcher.MatchFile("find/form", File(@"src\Gipper\Find\FindForm.cs"));

			Assert.NotNull(match);
			Assert.Equal(new[] { 11, 12, 13, 14 }, match.DirectoryHighlights); // "Find" in src\Gipper\Find
			Assert.Equal(new[] { 4, 5, 6, 7 }, match.FileNameHighlights);
		}

		[Fact]
		public void MatchFile_PathTermRequiresOrder()
		{
			Assert.Null(FileMatcher.MatchFile("form/find", File(@"src\Gipper\Find\FindForm.cs")));
		}

		[Fact]
		public void MatchFile_BackslashWorksLikeSlash()
		{
			Assert.NotNull(FileMatcher.MatchFile(@"gipper\ff", File(@"src\Gipper\Find\FindForm.cs")));
		}

		[Fact]
		public void Match_RanksNamesStartingWithTheQueryFirst()
		{
			var files = new[]
			{
				File(@"Find\FindForm.cs"),
				File(@"Forms\GipperForm.cs"),
				File(@"Helpers\FormatHelper.cs"),
				File(@"Readme.md"),
			};

			string[] names = FileMatcher.Match("form", files).Select(m => m.File.FileName).ToArray();

			Assert.Equal(new[] { "FormatHelper.cs", "FindForm.cs", "GipperForm.cs" }, names);
		}

		[Fact]
		public void Match_BreaksTiesByShorterPath()
		{
			var files = new[] { File(@"deep\er\Alpha.cs"), File(@"Alpha.cs") };

			string[] paths = FileMatcher.Match("alp", files).Select(m => m.File.ToString()).ToArray();

			Assert.Equal(new[] { "Alpha.cs", @"Alpha.cs (deep\er)" }, paths);
		}

		[Fact]
		public void Match_EmptyQueryListsEverythingAlphabetically()
		{
			var files = new[] { File(@"deep\er\Alpha.cs"), File(@"Beta.cs"), File(@"Alpha.cs") };

			string[] paths = FileMatcher.Match("  ", files).Select(m => m.File.ToString()).ToArray();

			Assert.Equal(new[] { "Alpha.cs", @"Alpha.cs (deep\er)", "Beta.cs" }, paths);
		}

		[Fact]
		public void SolutionFile_DirectoryIsRelativeToRoot()
		{
			Assert.Equal(@"src\Gipper", File(@"src\Gipper\GipperPackage.cs").Directory);
			Assert.Equal("", File("Taskfile.yml").Directory);
			Assert.Equal(@"D:\elsewhere", new SolutionFile(@"D:\elsewhere\x.cs", Root).Directory);
		}
	}
}
