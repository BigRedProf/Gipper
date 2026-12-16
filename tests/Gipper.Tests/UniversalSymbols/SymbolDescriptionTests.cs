using Gipper.UniversalSymbols;
using Xunit;

namespace Gipper.Tests.UniversalSymbols
{
	public class SymbolDescriptionTests
	{
		[Fact]
		public void Member_GivesContainerAndProject()
		{
			SymbolDescription parsed = SymbolDescription.Parse("in ActionSheetArguments (project Controls.Core (net8.0, net8.0-android, netstandard2.0))");
			Assert.Equal("ActionSheetArguments", parsed.Container);
			Assert.Null(parsed.FileName);
			Assert.Equal("Controls.Core", parsed.Project);
		}

		[Fact]
		public void Type_GivesFileAndProject()
		{
			SymbolDescription parsed = SymbolDescription.Parse("ImageButton.cs - Controls.Core (net8.0, net8.0-android)");
			Assert.Null(parsed.Container);
			Assert.Equal("ImageButton.cs", parsed.FileName);
			Assert.Equal("Controls.Core", parsed.Project);
		}

		[Fact]
		public void ProjectOnly()
		{
			SymbolDescription parsed = SymbolDescription.Parse("project Core.UnitTests");
			Assert.Null(parsed.Container);
			Assert.Null(parsed.FileName);
			Assert.Equal("Core.UnitTests", parsed.Project);
		}

		[Fact]
		public void MemberWithoutProject()
		{
			Assert.Equal("Outer.Inner", SymbolDescription.Parse("in Outer.Inner").Container);
		}

		[Theory]
		[InlineData("")]
		[InlineData(null)]
		[InlineData("something else entirely")]
		public void UnknownShapes_GiveNothing(string description)
		{
			SymbolDescription parsed = SymbolDescription.Parse(description);
			Assert.Null(parsed.Container);
			Assert.Null(parsed.FileName);
			Assert.Null(parsed.Project);
		}

		[Fact]
		public void Entry_ShowsContainerForMembersAndFileForTypes()
		{
			Assert.Equal("ActionSheetArguments", new SymbolEntry("Buttons", "Property", "in ActionSheetArguments (project Controls.Core (net8.0))", null, null).Detail);
			Assert.Equal("ImageButton.cs", new SymbolEntry("ImageButton", "Class", "ImageButton.cs - Controls.Core (net8.0)", null, null).Detail);
		}
	}
}
