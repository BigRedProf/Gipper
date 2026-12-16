using System.Collections.Generic;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// Splits a name into the "words" a query term can start at: <c>GipperTaggerBase.cs</c> has words
	/// <c>Gipper</c>, <c>Tagger</c>, <c>Base</c> and <c>cs</c>.
	/// </summary>
	internal static class WordSplitter
	{
		#region methods
		/// <summary>
		/// Returns the index of the first character of every word. A word starts at the first letter or digit of
		/// the text, after a separator (anything that is not a letter or digit, such as <c>.</c>, <c>_</c>,
		/// <c>-</c> or a space), at a lower-to-upper case change (<c>tagB</c>), at the last capital of a run of
		/// capitals followed by a lower-case letter (<c>XMLParser</c> gives <c>XML</c>, <c>Parser</c>), and where
		/// letters and digits meet (<c>Form2</c> gives <c>Form</c>, <c>2</c>).
		/// </summary>
		public static int[] GetWordStarts(string text)
		{
			var starts = new List<int>();
			for(int i = 0; i < text.Length; ++i)
			{
				char c = text[i];
				if(!char.IsLetterOrDigit(c))
					continue;

				if(i == 0)
				{
					starts.Add(i);
					continue;
				}

				char previous = text[i - 1];
				bool isStart =
					!char.IsLetterOrDigit(previous)
					|| (char.IsUpper(c) && char.IsLower(previous))
					|| (char.IsUpper(c) && char.IsUpper(previous) && i + 1 < text.Length && char.IsLower(text[i + 1]))
					|| (char.IsDigit(c) != char.IsDigit(previous));

				if(isStart)
					starts.Add(i);
			}
			return starts.ToArray();
		}
		#endregion
	}
}
