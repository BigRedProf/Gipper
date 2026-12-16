using System.Collections.Generic;

namespace Gipper.FilterWindow
{
	/// <summary>
	/// One row of a filter window: a name with matched characters to highlight, then a dimmed detail (a file's
	/// directory, a symbol's container). Free of Visual Studio and WPF types so matchers can be unit-tested.
	/// </summary>
	public interface IListEntry
	{
		string Name { get; }

		/// <summary>Sorted indexes into <see cref="Name"/> of matched characters.</summary>
		IReadOnlyList<int> NameHighlights { get; }

		/// <summary>Shown dimmed after the name; may be empty.</summary>
		string Detail { get; }

		/// <summary>Sorted indexes into <see cref="Detail"/> of matched characters.</summary>
		IReadOnlyList<int> DetailHighlights { get; }

		string ToolTip { get; }

		/// <summary>An image drawn before the name (a WPF <c>ImageSource</c>), or null.</summary>
		object Icon { get; }

		/// <summary>Nesting level, drawn as indentation (a member inside its type); 0 for none.</summary>
		int Indent { get; }
	}
}
