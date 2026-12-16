using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis;

namespace Gipper.Taggers
{
	public static class CSharpExtensions
	{
		public static SyntaxKind CSharpKind(this SyntaxNode node)
		{
			return node.Kind();
		}
	}
}
