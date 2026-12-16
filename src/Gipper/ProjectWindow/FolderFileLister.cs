using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// Lists the files of a folder opened with File > Open > Folder, where there are no projects to ask. Inside a git
	/// repository that is <c>git ls-files</c>: tracked files plus untracked ones that are not ignored, which is what
	/// a developer thinks of as "the source". Elsewhere it walks the disk, skipping build output and tool folders.
	/// Free of Visual Studio types so it can be unit-tested.
	/// </summary>
	public static class FolderFileLister
	{
		#region fields
		// Directory names never worth listing when walking the disk, nor reacting to when watching it.
		private static readonly HashSet<string> ExcludedDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			".git", ".vs", ".vscode", ".idea", "bin", "obj", "node_modules", "packages", "artifacts", "TestResults",
		};

		#endregion

		#region methods
		/// <summary>
		/// Absolute paths of the folder's files. Tries each git executable in turn (null entries are skipped), then
		/// falls back to walking the disk.
		/// </summary>
		public static IReadOnlyList<string> List(string root, params string[] gitExecutables)
		{
			if(root == null)
				throw new ArgumentNullException(nameof(root));

			foreach(string git in (gitExecutables ?? new string[0]).Where(g => !string.IsNullOrEmpty(g)))
			{
				IReadOnlyList<string> files = TryListWithGit(root, git, out bool gitMissing);
				if(files != null)
					return files;
				if(!gitMissing)
					break; // git ran but this is not a repository (or it failed): walking is the answer
			}

			return Walk(root);
		}

		/// <summary>
		/// Whether a change at <paramref name="path"/> can be ignored: it is inside a directory the listing skips,
		/// such as <c>bin</c> or <c>.git</c>.
		/// </summary>
		public static bool IsExcludedPath(string root, string path)
		{
			string relative = path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path;
			foreach(string part in relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
			{
				if(ExcludedDirectoryNames.Contains(part))
					return true;
			}
			return false;
		}

		/// <summary>Walks the disk under <paramref name="root"/>, skipping excluded and hidden directories.</summary>
		public static IReadOnlyList<string> Walk(string root)
		{
			var files = new List<string>();
			var pending = new Stack<string>();
			pending.Push(root);
			while(pending.Count > 0)
			{
				string directory = pending.Pop();
				try
				{
					files.AddRange(Directory.EnumerateFiles(directory));
					foreach(string child in Directory.EnumerateDirectories(directory))
					{
						var info = new DirectoryInfo(child);
						if(ExcludedDirectoryNames.Contains(info.Name) || (info.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0)
							continue;
						pending.Push(child);
					}
				}
				catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
				{
					// Unreadable directory: leave it out.
				}
			}
			return files;
		}
		#endregion

		#region private methods
		private static IReadOnlyList<string> TryListWithGit(string root, string git, out bool gitMissing)
		{
			gitMissing = false;
			var startInfo = new ProcessStartInfo(git, "-c core.quotepath=off ls-files -z --cached --others --exclude-standard")
			{
				WorkingDirectory = root,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Encoding.UTF8,
			};

			try
			{
				using(Process process = Process.Start(startInfo))
				{
					// Drain stderr in the background so it cannot fill up and stall git, then read the listing. ls-files
					// works on the local index only, so it does not wait on the network or on credentials.
					process.ErrorDataReceived += (sender, e) => { };
					process.BeginErrorReadLine();
					string output = process.StandardOutput.ReadToEnd();
					process.WaitForExit();
					if(process.ExitCode != 0)
						return null;

					// git lists paths relative to the working directory, '/'-separated. A path listed as deleted or
					// a submodule directory is weeded out later, when paths are checked against the disk.
					return output
						.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries)
						.Select(relative => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)))
						.ToArray();
				}
			}
			catch(Win32Exception)
			{
				gitMissing = true; // not at this path / not on PATH
				return null;
			}
		}
		#endregion
	}
}
