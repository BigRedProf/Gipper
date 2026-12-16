using Gipper.ProjectWindow;
using Xunit;

namespace Gipper.Tests.ProjectWindow
{
	public class WordSplitterTests
	{
		[Theory]
		[InlineData("GipperTaggerBase.cs", new[] { 0, 6, 12, 17 })]
		[InlineData("XMLParser", new[] { 0, 3 })]
		[InlineData("Form2Helper", new[] { 0, 4, 5 })]
		[InlineData("snake_case-name.txt", new[] { 0, 6, 11, 16 })]
		[InlineData(".gitignore", new[] { 1 })]
		[InlineData("README.md", new[] { 0, 7 })]
		[InlineData("", new int[0])]
		public void GetWordStarts_FindsWordBoundaries(string text, int[] expected)
		{
			Assert.Equal(expected, WordSplitter.GetWordStarts(text));
		}
	}
}
