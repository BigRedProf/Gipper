using System;
using System.Runtime.InteropServices;

using Gipper.FilterWindow;

using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;

namespace Gipper.ProjectWindow
{
	/// <summary>
	/// Project Window: a keyboard-first list of the solution's files, filtered as you type. See
	/// docs/project-window.md.
	/// </summary>
	[Guid("6B1F4C1E-3E0A-4B8E-9C61-0D4B2C7A9E15")]
	public sealed class ProjectWindowPane : ToolWindowPane
	{
		#region fields
		private SolutionFileIndex _index;
		private FilterWindowControl _control;
		#endregion

		#region constructors
		public ProjectWindowPane()
			: base(null)
		{
			Caption = "Project Window";
		}
		#endregion

		#region methods
		/// <summary>Clears the filter and puts the keyboard in it, ready for a new search.</summary>
		public void StartNewSearch()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			_control?.StartNewSearch();
		}
		#endregion

		#region ToolWindowPane methods
		protected override void OnCreate()
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			base.OnCreate();

			// The package's factory tracks this work, so Visual Studio waits for it (or cancels it) on shutdown.
			JoinableTaskFactory joinableTaskFactory = (Package as AsyncPackage)?.JoinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;
			_index = new SolutionFileIndex(joinableTaskFactory);
			_control = new FilterWindowControl(new ProjectWindowModel(_index), joinableTaskFactory,
				() => Frame as IVsWindowFrame, isPopup: false);
			Content = _control;
		}

		protected override void Dispose(bool disposing)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(disposing && _index != null)
			{
				_index.Dispose();
				_index = null;
			}
			base.Dispose(disposing);
		}
		#endregion
	}
}
