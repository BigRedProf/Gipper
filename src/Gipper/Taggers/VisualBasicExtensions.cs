using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis;

namespace Gipper.Taggers
{
	public static class VbExtensions
	{
		public static SyntaxKind VbKind(this SyntaxNode node)
		{
			return node.Kind();
		}
	}
}
