using System;

namespace Gipper.UniversalSymbols
{
	/// <summary>
	/// Picks apart the description Visual Studio's NavigateTo gives a symbol, which reads like
	/// <c>in ActionSheetArguments (project Controls.Core (net8.0, net8.0-android))</c> for a member,
	/// <c>ImageButton.cs - Controls.Core (net8.0, net8.0-android)</c> for a type, or
	/// <c>project Controls.Core (net8.0)</c>. Any part may be missing; unknown shapes yield nothing.
	/// </summary>
	public sealed class SymbolDescription
	{
		#region fields
		private const string InPrefix = "in ";
		private const string ProjectPrefix = "project ";
		private const string FileSeparator = " - ";
		#endregion

		#region constructors
		private SymbolDescription(string container, string fileName, string project)
		{
			Container = container;
			FileName = fileName;
			Project = project;
		}
		#endregion

		#region properties
		/// <summary>The containing type of a member, or null.</summary>
		public string Container { get; }

		/// <summary>The file a type is declared in, or null.</summary>
		public string FileName { get; }

		/// <summary>The project name, without its target frameworks, or null.</summary>
		public string Project { get; }
		#endregion

		#region methods
		public static SymbolDescription Parse(string description)
		{
			string text = (description ?? string.Empty).Trim();

			if(text.StartsWith(InPrefix, StringComparison.Ordinal))
			{
				string rest = text.Substring(InPrefix.Length);
				int projectStart = rest.LastIndexOf(" (" + ProjectPrefix, StringComparison.Ordinal);
				if(projectStart < 0)
					return new SymbolDescription(NullIfEmpty(rest), null, null);
				string project = ProjectName(rest.Substring(projectStart + 2 + ProjectPrefix.Length).TrimEnd(')'));
				return new SymbolDescription(NullIfEmpty(rest.Substring(0, projectStart)), null, project);
			}

			if(text.StartsWith(ProjectPrefix, StringComparison.Ordinal))
				return new SymbolDescription(null, null, ProjectName(text.Substring(ProjectPrefix.Length)));

			int separator = text.IndexOf(FileSeparator, StringComparison.Ordinal);
			if(separator > 0)
			{
				return new SymbolDescription(null, NullIfEmpty(text.Substring(0, separator)),
					ProjectName(text.Substring(separator + FileSeparator.Length)));
			}

			return new SymbolDescription(null, null, null);
		}
		#endregion

		#region private methods
		// "Controls.Core (net8.0, net8.0-android)" -> "Controls.Core"
		private static string ProjectName(string text)
		{
			int frameworks = text.IndexOf(" (", StringComparison.Ordinal);
			return NullIfEmpty((frameworks >= 0 ? text.Substring(0, frameworks) : text).Trim());
		}

		private static string NullIfEmpty(string text)
		{
			return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
		}
		#endregion
	}
}
