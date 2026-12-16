using System;
using System.Collections.Generic;
using System.IO;

using Gipper.FilterWindow;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// One file of the solution as Project Window shows and matches it: the file name, plus the directory it
	/// lives in relative to the solution. Immutable, and free of Visual Studio types so it can be unit-tested.
	/// </summary>
	public sealed class SolutionFile
	{
		#region constructors
		public SolutionFile(string fullPath, string rootDirectory)
		{
			if(fullPath == null)
				throw new ArgumentNullException(nameof(fullPath));

			FullPath = fullPath;
			FileName = Path.GetFileName(fullPath);
			Directory = GetDisplayDirectory(Path.GetDirectoryName(fullPath) ?? string.Empty, rootDirectory);
			FileNameWordStarts = WordSplitter.GetWordStarts(FileName);
			DirectorySegments = GetSegments(Directory);
		}
		#endregion

		#region properties
		/// <summary>The absolute path, used to open the file.</summary>
		public string FullPath { get; }

		/// <summary>The file name with extension, e.g. <c>FindForm.cs</c>.</summary>
		public string FileName { get; }

		/// <summary>
		/// The containing directory relative to the solution root (e.g. <c>src\Gipper\Find</c>), empty for files in
		/// the root itself, or the absolute directory for files outside it.
		/// </summary>
		public string Directory { get; }

		internal int[] FileNameWordStarts { get; }

		internal IReadOnlyList<Segment> DirectorySegments { get; }
		#endregion

		#region object methods
		public override string ToString()
		{
			return Directory.Length == 0 ? FileName : FileName + " (" + Directory + ")";
		}
		#endregion

		#region private methods
		private static string GetDisplayDirectory(string directory, string rootDirectory)
		{
			if(string.IsNullOrEmpty(rootDirectory))
				return directory;

			string root = rootDirectory.TrimEnd('\\', '/');
			if(string.Equals(directory, root, StringComparison.OrdinalIgnoreCase))
				return string.Empty;

			string rootWithSeparator = root + Path.DirectorySeparatorChar;
			if(directory.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
				return directory.Substring(rootWithSeparator.Length);

			return directory;
		}

		private static IReadOnlyList<Segment> GetSegments(string directory)
		{
			var segments = new List<Segment>();
			int start = 0;
			for(int i = 0; i <= directory.Length; ++i)
			{
				if(i == directory.Length || directory[i] == '\\' || directory[i] == '/')
				{
					if(i > start)
					{
						string text = directory.Substring(start, i - start);
						segments.Add(new Segment(text, start, WordSplitter.GetWordStarts(text)));
					}
					start = i + 1;
				}
			}
			return segments;
		}
		#endregion

		#region nested types
		/// <summary>One directory name within <see cref="Directory"/>, with its offset there.</summary>
		internal sealed class Segment
		{
			public Segment(string text, int offset, int[] wordStarts)
			{
				Text = text;
				Offset = offset;
				WordStarts = wordStarts;
			}

			public string Text { get; }
			public int Offset { get; }
			public int[] WordStarts { get; }
		}
		#endregion
	}
}
