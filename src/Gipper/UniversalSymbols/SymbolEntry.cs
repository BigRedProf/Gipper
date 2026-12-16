using System;

using Gipper.FilterWindow;

namespace Gipper.UniversalSymbols
{
	/// <summary>
	/// One symbol as Universal Symbols lists and matches it: its name and kind, plus where it lives. Immutable, and
	/// free of Visual Studio types (the navigation handle and icon are opaque) so it can be unit-tested.
	/// </summary>
	public sealed class SymbolEntry
	{
		#region constructors
		/// <param name="name">The symbol's name, e.g. <c>ButtonHandler</c>.</param>
		/// <param name="kind">Its kind as Visual Studio names it: Class, Method, Property, ...</param>
		/// <param name="description">Where it lives, as Visual Studio describes it (see <see cref="SymbolDescription"/>).</param>
		/// <param name="handle">What opens the definition; opaque here.</param>
		/// <param name="icon">The kind's image, or null; opaque here.</param>
		public SymbolEntry(string name, string kind, string description, object handle, object icon)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Kind = kind ?? string.Empty;
			Description = description ?? string.Empty;
			Handle = handle;
			Icon = icon;

			SymbolDescription parsed = SymbolDescription.Parse(Description);
			Detail = parsed.Container ?? parsed.FileName ?? parsed.Project ?? string.Empty;
			IsType = IsTypeKind(Kind);
			Key = Kind + "|" + Name + "|" + Description;
			NameWordStarts = WordSplitter.GetWordStarts(Name);
			DetailWordStarts = WordSplitter.GetWordStarts(Detail);
		}
		#endregion

		#region properties
		public string Name { get; }
		public string Kind { get; }

		/// <summary>The full description, shown as the tooltip.</summary>
		public string Description { get; }

		/// <summary>
		/// The short place shown after the name: the containing type for members, the file for types, else the
		/// project.
		/// </summary>
		public string Detail { get; }

		/// <summary>Classes, structs, interfaces, enums, delegates and modules rank before members.</summary>
		public bool IsType { get; }

		/// <summary>Identifies the symbol across listings, so a newer listing replaces an older one.</summary>
		public string Key { get; }

		public object Handle { get; }
		public object Icon { get; }

		internal int[] NameWordStarts { get; }
		internal int[] DetailWordStarts { get; }
		#endregion

		#region object methods
		public override string ToString()
		{
			return Detail.Length == 0 ? Name : Name + " (" + Detail + ")";
		}
		#endregion

		#region private methods
		private static bool IsTypeKind(string kind)
		{
			switch(kind)
			{
				case "Class":
				case "Structure":
				case "Interface":
				case "Enum":
				case "Delegate":
				case "Module":
					return true;
				default:
					return false;
			}
		}
		#endregion
	}
}
