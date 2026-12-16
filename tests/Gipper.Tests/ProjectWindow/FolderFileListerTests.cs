using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Gipper.ProjectWindow;
using Xunit;

namespace Gipper.Tests.ProjectWindow
{
	public sealed class FolderFileListerTests : IDisposable
	{
		private readonly string _root = Path.Combine(Path.GetTempPath(), "GipperFolderFileListerTests", Guid.NewGuid().ToString("N"));

		public FolderFileListerTests()
		{
			Touch(@"README.md");
			Touch(@"src\App\Program.cs");
			Touch(@"src\App\bin\Debug\App.dll");
			Touch(@"src\App\obj\project.assets.json");
			Touch(@"web\node_modules\left-pad\index.js");
			Touch(@"build\output.log");
		}

		public void Dispose()
		{
			try { Directory.Delete(_root, recursive: true); } catch(IOException) { }
		}

		[Fact]
		public void Walk_SkipsBuildOutputAndToolFolders()
		{
			Assert.Equal(
				new[] { @"build\output.log", @"README.md", @"src\App\Program.cs" },
				Relative(FolderFileLister.Walk(_root)));
		}

		[Fact]
		public void List_WithoutGit_Walks()
		{
			Assert.Equal(
				Relative(FolderFileLister.Walk(_root)),
				Relative(FolderFileLister.List(_root, @"C:\no\such\git.exe")));
		}

		[Fact]
		public void List_InGitRepository_HonorsGitignore()
		{
			if(!RunGit("init -q"))
				return; // no git on this machine
			File.WriteAllText(Path.Combine(_root, ".gitignore"), "build/\nbin/\nobj/\nnode_modules/\n");

			Assert.Equal(
				new[] { @".gitignore", @"README.md", @"src\App\Program.cs" },
				Relative(FolderFileLister.List(_root, "git")));
		}

		[Theory]
		[InlineData(@"src\App\bin\Debug\App.dll", true)]
		[InlineData(@".git\index.lock", true)]
		[InlineData(@"src\App\Program.cs", false)]
		[InlineData(@"src\Binary\Reader.cs", false)]
		public void IsExcludedPath(string relative, bool expected)
		{
			Assert.Equal(expected, FolderFileLister.IsExcludedPath(_root, Path.Combine(_root, relative)));
		}

		private void Touch(string relative)
		{
			string path = Path.Combine(_root, relative);
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			File.WriteAllText(path, string.Empty);
		}

		private string[] Relative(System.Collections.Generic.IEnumerable<string> paths)
		{
			return paths.Select(p => Path.GetRelativePath(_root, p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
		}

		private bool RunGit(string arguments)
		{
			try
			{
				using Process process = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = _root, UseShellExecute = false, CreateNoWindow = true });
				process.WaitForExit();
				return process.ExitCode == 0;
			}
			catch(System.ComponentModel.Win32Exception)
			{
				return false;
			}
		}
	}
}
