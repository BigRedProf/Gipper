using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Gipper.FileSymbols;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.VisualBasic;
using Xunit;

namespace Gipper.Tests.FileSymbols
{
	public class FileOutlineBuilderTests
	{
		private const string CSharpSource = @"
using System;

namespace Demo;

public class Button : IDisposable
{
	private int _clicks, _presses;
	public const string Label = ""OK"";

	public Button() { }
	static Button() { }
	~Button() { }

	public event EventHandler Clicked;

	public int Count { get; set; }
	public string this[int index] => null;

	public void OnClick() { int local = 0; void Inner() { } }
	protected void OnClick(string reason, ref int count) { }
	internal static Button operator +(Button a, Button b) => a;
	void IDisposable.Dispose() { }

	private class Painter
	{
		public void Paint() { }
	}
}

public enum Shape { Round, Square }

public interface IClickable { void Click(); }

public delegate void ClickHandler(object sender);
";

		private const string VisualBasicSource = @"
Public Class Form1
	Private _count As Integer
	Public Sub New()
	End Sub
	Public Sub Clicked(sender As Object)
		Dim local As Integer = 0
	End Sub
	Public Function Total() As Integer
		Return 0
	End Function
	Public Property Name As String
End Class

Module Helpers
	Sub Help()
	End Sub
End Module
";

		private static (IReadOnlyList<FileSymbol> Symbols, string Source) BuildCSharp(string source = CSharpSource)
		{
			SyntaxTree tree = CSharpSyntaxTree.ParseText(source);
			var compilation = CSharpCompilation.Create("Test", new[] { tree },
				new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) });
			return (FileOutlineBuilder.Build(tree.GetRoot(), compilation.GetSemanticModel(tree), CancellationToken.None), source);
		}

		private static IReadOnlyList<FileSymbol> BuildVisualBasic()
		{
			SyntaxTree tree = VisualBasicSyntaxTree.ParseText(VisualBasicSource);
			var compilation = VisualBasicCompilation.Create("Test", new[] { tree },
				new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) });
			return FileOutlineBuilder.Build(tree.GetRoot(), compilation.GetSemanticModel(tree), CancellationToken.None);
		}

		private static string Describe(FileSymbol symbol)
		{
			return $"{new string(' ', symbol.Depth * 2)}{symbol.Kind} {symbol.Accessibility} {symbol.Name} {symbol.Detail}".TrimEnd();
		}

		[Fact]
		public void CSharp_ListsTypesAndMembersInFileOrder()
		{
			string[] expected =
			{
				"Class Public Button",
				"  Field Private _clicks int",
				"  Field Private _presses int",
				"  Constant Public Label string",
				"  Method Public Button ()",
				"  Method Private Button ()",
				"  Method Protected ~Button ()",
				"  Event Public Clicked EventHandler",
				"  Property Public Count int",
				"  Property Public this [int] string",
				"  Method Public OnClick ()",
				"  Method Protected OnClick (string, ref int)",
				"  Operator Internal operator + (Button, Button)",
				"  Method Private IDisposable.Dispose ()",
				"  Class Private Painter",
				"    Method Public Paint ()",
				"Enumeration Public Shape",
				"  EnumerationItem Public Round",
				"  EnumerationItem Public Square",
				"Interface Public IClickable",
				"  Method Public Click ()",
				"Delegate Public ClickHandler",
			};

			Assert.Equal(expected, BuildCSharp().Symbols.Select(Describe).ToArray());
		}

		[Fact]
		public void CSharp_KnowsContainersAndNamePositions()
		{
			var (symbols, source) = BuildCSharp();
			FileSymbol paint = symbols.Single(s => s.Name == "Paint");
			Assert.Equal("Button.Painter", paint.Container);
			Assert.Equal(source.IndexOf("Paint()"), paint.NamePosition);
		}

		[Fact]
		public void CSharp_FieldSpansCoverTheWholeDeclaration()
		{
			var (symbols, source) = BuildCSharp();
			FileSymbol presses = symbols.Single(s => s.Name == "_presses");
			Assert.Equal(source.IndexOf("private int _clicks"), presses.Start);
		}

		[Fact]
		public void FindAt_ReturnsTheInnermostDeclaration()
		{
			var (symbols, source) = BuildCSharp();
			var outline = new FileOutline("Button.cs", null, symbols);

			Assert.Equal("OnClick", outline.FindAt(source.IndexOf("int local")).Name);
			Assert.Equal("Paint", outline.FindAt(source.IndexOf("public void Paint") + 3).Name);
			Assert.Equal("Painter", outline.FindAt(source.IndexOf("private class Painter")).Name);
			Assert.Equal("Button", outline.FindAt(source.IndexOf("\n\n\tpublic event") + 1).Name);
			Assert.Null(outline.FindAt(source.IndexOf("using System")));
		}

		[Fact]
		public void VisualBasic_ListsTypesAndMembers()
		{
			string[] expected =
			{
				"Class Public Form1",
				"  Field Private _count Integer",
				"  Method Public New ()",
				"  Method Public Clicked (Object)",
				"  Method Public Total ()",
				"  Property Public Name String",
				"Module Internal Helpers",
				"  Method Public Help ()",
			};

			Assert.Equal(expected, BuildVisualBasic().Select(Describe).ToArray());
		}

		[Fact]
		public void VisualBasic_MemberSpansCoverTheWholeBlock()
		{
			IReadOnlyList<FileSymbol> symbols = BuildVisualBasic();
			var outline = new FileOutline("Form1.vb", null, symbols);
			Assert.Equal("Clicked", outline.FindAt(VisualBasicSource.IndexOf("Dim local")).Name);
		}
	}
}
