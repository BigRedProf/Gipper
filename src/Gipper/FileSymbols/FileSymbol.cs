using System;

using Gipper.FilterWindow;

namespace Gipper.FileSymbols
{
	/// <summary>
	/// One type or member declared in a file, as File Symbols lists it: its name, where it sits in the file, and how
	/// deeply it is nested. Free of Visual Studio and Roslyn types so it can be unit-tested.
	/// </summary>
	public sealed class FileSymbol
	{
		#region constructors
		/// <param name="name">The name to show and match, e.g. <c>OnClick</c> or <c>operator +</c>.</param>
		/// <param name="kind">Its kind, named as Visual Studio's images are: Class, Method, Property, Field, ...</param>
		/// <param name="accessibility">Public, Protected, Internal or Private, for the image.</param>
		/// <param name="detail">Shown dimmed after the name: parameter types, a property's type, ...</param>
		/// <param name="container">The enclosing types, dotted (e.g. <c>Outer.Inner</c>), or empty.</param>
		/// <param name="depth">How many types enclose it: 0 for a top-level type, 1 for its members.</param>
		/// <param name="start">Where the declaration starts in the file.</param>
		/// <param name="end">Where it ends (exclusive).</param>
		/// <param name="namePosition">Where its name is: where going to it puts the caret.</param>
		/// <param name="description">The full declaration, for the tooltip.</param>
		public FileSymbol(string name, string kind, string accessibility, string detail, string container, int depth,
			int start, int end, int namePosition, string description)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Kind = kind ?? string.Empty;
			Accessibility = accessibility ?? string.Empty;
			Detail = detail ?? string.Empty;
			Container = container ?? string.Empty;
			Depth = depth;
			Start = start;
			End = end;
			NamePosition = namePosition;
			Description = description ?? string.Empty;

			Key = Kind + "|" + Container + "|" + Name + "|" + Detail;
			NameWordStarts = WordSplitter.GetWordStarts(Name);
			DetailWordStarts = WordSplitter.GetWordStarts(Detail);
		}
		#endregion

		#region properties
		public string Name { get; }
		public string Kind { get; }
		public string Accessibility { get; }
		public string Detail { get; }
		public string Container { get; }
		public int Depth { get; }
		public int Start { get; }
		public int End { get; }
		public int NamePosition { get; }
		public string Description { get; }

		/// <summary>Identifies the symbol across edits of the file, to keep it selected.</summary>
		public string Key { get; }

		/// <summary>The kind's image, or null; opaque here. Set once, before the symbol is published.</summary>
		public object Icon { get; set; }

		public bool IsType
		{
			get
			{
				switch(Kind)
				{
					case "Class":
					case "Structure":
					case "Interface":
					case "Enumeration":
					case "Delegate":
					case "Module":
						return true;
					default:
						return false;
				}
			}
		}

		internal int[] NameWordStarts { get; }
		internal int[] DetailWordStarts { get; }
		#endregion

		#region object methods
		public override string ToString()
		{
			return Detail.Length == 0 ? Name : Name + " " + Detail;
		}
		#endregion
	}
}
