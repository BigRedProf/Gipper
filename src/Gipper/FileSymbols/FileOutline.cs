using System.Collections.Generic;

namespace Gipper.FileSymbols
{
	/// <summary>
	/// The symbols of one version of one file, in document order. Immutable once published; free of Visual Studio
	/// types (the file version is opaque) so it can be unit-tested.
	/// </summary>
	public sealed class FileOutline
	{
		#region fields
		public static readonly FileOutline Empty = new FileOutline(null, null, new FileSymbol[0]);
		#endregion

		#region constructors
		/// <param name="fileName">The file's name, for the status line, or null for no file.</param>
		/// <param name="version">The text the positions refer to (an editor snapshot); opaque here.</param>
		public FileOutline(string fileName, object version, IReadOnlyList<FileSymbol> symbols)
		{
			FileName = fileName;
			Version = version;
			Symbols = symbols ?? new FileSymbol[0];
		}
		#endregion

		#region properties
		public string FileName { get; }
		public object Version { get; }
		public IReadOnlyList<FileSymbol> Symbols { get; }
		#endregion

		#region methods
		/// <summary>
		/// The innermost symbol whose declaration contains <paramref name="position"/>: the member the caret is in,
		/// else its type. Null outside every declaration.
		/// </summary>
		public FileSymbol FindAt(int position)
		{
			FileSymbol best = null;
			foreach(FileSymbol symbol in Symbols)
			{
				if(position < symbol.Start || position > symbol.End)
					continue;
				if(best == null || symbol.Depth > best.Depth || (symbol.Depth == best.Depth && symbol.End - symbol.Start < best.End - best.Start))
					best = symbol;
			}
			return best;
		}
		#endregion
	}
}
