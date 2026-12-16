using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using Microsoft.CodeAnalysis;

namespace Gipper.FileSymbols
{
	/// <summary>
	/// Lists the types and members declared in one file, from Roslyn. Uses only Roslyn (no Visual Studio types), so
	/// it can be unit-tested against source text.
	/// </summary>
	/// <remarks>
	/// One walk serves C# and Visual Basic alike: for each syntax node the semantic model says what symbol, if any, it
	/// declares. Types are listed and walked into; members are listed and not walked into, so method bodies are never
	/// visited. Namespaces are walked through without being listed. Asking for declared symbols binds declarations
	/// only, not method bodies, so this stays cheap.
	/// </remarks>
	public static class FileOutlineBuilder
	{
		#region fields
		private static readonly SymbolDisplayFormat NameFormat = new SymbolDisplayFormat(
			typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
			genericsOptions: SymbolDisplayGenericsOptions.None,
			memberOptions: SymbolDisplayMemberOptions.IncludeExplicitInterface);

		private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.MinimallyQualifiedFormat;
		#endregion

		#region methods
		public static IReadOnlyList<FileSymbol> Build(SyntaxNode root, SemanticModel model, CancellationToken cancellationToken)
		{
			var symbols = new List<FileSymbol>();
			var walk = new Walk(model, symbols, cancellationToken);
			foreach(SyntaxNode child in root.ChildNodes())
				walk.Visit(child, child, null, string.Empty, 0);
			return symbols;
		}
		#endregion

		#region nested types
		private sealed class Walk
		{
			private readonly SemanticModel _model;
			private readonly List<FileSymbol> _symbols;
			private readonly CancellationToken _cancellationToken;

			public Walk(SemanticModel model, List<FileSymbol> symbols, CancellationToken cancellationToken)
			{
				_model = model;
				_symbols = symbols;
				_cancellationToken = cancellationToken;
			}

			/// <param name="memberRoot">The node directly inside the enclosing type that holds this one: a member's
			/// whole declaration (a field's, say, when the symbol comes from one of its variables).</param>
			public void Visit(SyntaxNode node, SyntaxNode memberRoot, ISymbol container, string containerName, int depth)
			{
				_cancellationToken.ThrowIfCancellationRequested();
				ISymbol symbol = GetDeclaredSymbol(node);

				if(symbol == null || symbol is INamespaceSymbol)
				{
					foreach(SyntaxNode child in node.ChildNodes())
						Visit(child, symbol is INamespaceSymbol ? child : memberRoot, container, containerName, depth);
					return;
				}

				// Visual Basic declares a type or member both on its block and on the block's first statement.
				if(SymbolEqualityComparer.Default.Equals(symbol, container))
					return;

				if(symbol is INamedTypeSymbol type)
				{
					string kind = GetTypeKind(type);
					if(kind == null)
						return;

					Add(symbol, node, node, type.Name, kind, GetTypeParameters(type), containerName, depth);
					if(type.TypeKind == TypeKind.Delegate)
						return;

					string name = containerName.Length == 0 ? type.Name : containerName + "." + type.Name;
					foreach(SyntaxNode child in node.ChildNodes())
						Visit(child, child, type, name, depth + 1);
					return;
				}

				if(container == null)
					return; // top-level statements' locals and functions

				switch(symbol)
				{
					case IMethodSymbol method when IsListedMethod(method):
						Add(symbol, node, memberRoot, GetMethodName(method), GetMethodKind(method), GetParameters(method.Parameters, "(", ")"), containerName, depth);
						break;
					case IPropertySymbol property:
						string name = property.IsIndexer && property.Language == LanguageNames.CSharp ? "this" : property.Name;
						string detail = property.Parameters.Length > 0 ? GetParameters(property.Parameters, property.Language == LanguageNames.CSharp ? "[" : "(", property.Language == LanguageNames.CSharp ? "]" : ")") + " " : string.Empty;
						Add(symbol, node, memberRoot, name, "Property", detail + property.Type.ToDisplayString(TypeFormat), containerName, depth);
						break;
					case IEventSymbol @event:
						Add(symbol, node, memberRoot, @event.Name, "Event", @event.Type.ToDisplayString(TypeFormat), containerName, depth);
						break;
					case IFieldSymbol field when field.ContainingType?.TypeKind == TypeKind.Enum:
						Add(symbol, node, memberRoot, field.Name, "EnumerationItem", string.Empty, containerName, depth);
						break;
					case IFieldSymbol field:
						Add(symbol, node, memberRoot, field.Name, field.IsConst ? "Constant" : "Field", field.Type.ToDisplayString(TypeFormat), containerName, depth);
						break;
				}
				// Anything else (parameters, type parameters, accessors) is not listed, and nothing inside a member is.
			}

			private ISymbol GetDeclaredSymbol(SyntaxNode node)
			{
				try
				{
					return _model.GetDeclaredSymbol(node, _cancellationToken);
				}
				catch(OperationCanceledException)
				{
					throw;
				}
				catch(Exception)
				{
					return null; // a node the language cannot ask about
				}
			}

			private void Add(ISymbol symbol, SyntaxNode node, SyntaxNode span, string name, string kind, string detail, string containerName, int depth)
			{
				Location location = symbol.Locations.FirstOrDefault(l => l.IsInSource && l.SourceTree == node.SyntaxTree && node.FullSpan.Contains(l.SourceSpan.Start));
				int namePosition = location?.SourceSpan.Start ?? node.SpanStart;
				string accessibility = GetAccessibility(symbol.DeclaredAccessibility);
				string description = accessibility + " " + Describe(kind) + " " + symbol.ToDisplayString();

				_symbols.Add(new FileSymbol(name, kind, accessibility, detail, containerName, depth,
					span.SpanStart, span.Span.End, namePosition, description));
			}
		}

		private static string GetTypeKind(INamedTypeSymbol type)
		{
			switch(type.TypeKind)
			{
				case TypeKind.Class: return "Class";
				case TypeKind.Struct: return "Structure";
				case TypeKind.Interface: return "Interface";
				case TypeKind.Enum: return "Enumeration";
				case TypeKind.Delegate: return "Delegate";
				case TypeKind.Module: return "Module";
				default: return null;
			}
		}

		private static string GetTypeParameters(INamedTypeSymbol type)
		{
			if(type.TypeParameters.Length == 0)
				return string.Empty;
			string names = string.Join(", ", type.TypeParameters.Select(p => p.Name));
			return type.Language == LanguageNames.VisualBasic ? "(Of " + names + ")" : "<" + names + ">";
		}

		private static bool IsListedMethod(IMethodSymbol method)
		{
			switch(method.MethodKind)
			{
				case MethodKind.Ordinary:
				case MethodKind.Constructor:
				case MethodKind.StaticConstructor:
				case MethodKind.Destructor:
				case MethodKind.UserDefinedOperator:
				case MethodKind.Conversion:
				case MethodKind.ExplicitInterfaceImplementation:
				case MethodKind.DeclareMethod:
					return true;
				default:
					return false; // accessors, local functions, lambdas
			}
		}

		private static string GetMethodName(IMethodSymbol method)
		{
			switch(method.MethodKind)
			{
				case MethodKind.Constructor:
				case MethodKind.StaticConstructor:
					return method.Language == LanguageNames.VisualBasic ? "New" : method.ContainingType.Name;
				case MethodKind.Destructor:
					return "~" + method.ContainingType.Name;
				default:
					return method.ToDisplayString(NameFormat);
			}
		}

		private static string GetMethodKind(IMethodSymbol method)
		{
			return method.MethodKind == MethodKind.UserDefinedOperator || method.MethodKind == MethodKind.Conversion ? "Operator" : "Method";
		}

		private static string GetParameters(IEnumerable<IParameterSymbol> parameters, string open, string close)
		{
			return open + string.Join(", ", parameters.Select(GetParameter)) + close;
		}

		private static string GetParameter(IParameterSymbol parameter)
		{
			string type = parameter.Type.ToDisplayString(TypeFormat);
			if(parameter.Language == LanguageNames.VisualBasic)
				return parameter.RefKind != RefKind.None ? "ByRef " + type : type;

			switch(parameter.RefKind)
			{
				case RefKind.Ref: return "ref " + type;
				case RefKind.Out: return "out " + type;
				case RefKind.In: return "in " + type;
				default: return parameter.IsParams ? "params " + type : type;
			}
		}

		private static string GetAccessibility(Accessibility accessibility)
		{
			switch(accessibility)
			{
				case Accessibility.Public: return "Public";
				case Accessibility.Protected:
				case Accessibility.ProtectedOrInternal:
				case Accessibility.ProtectedAndInternal: return "Protected";
				case Accessibility.Internal: return "Internal";
				default: return "Private";
			}
		}

		private static string Describe(string kind)
		{
			switch(kind)
			{
				case "Structure": return "struct";
				case "Enumeration": return "enum";
				case "EnumerationItem": return "enum member";
				default: return kind.ToLowerInvariant();
			}
		}
		#endregion
	}
}
