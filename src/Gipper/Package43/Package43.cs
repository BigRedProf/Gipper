using System;
using System.ComponentModel.Design;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

using EnvDTE;
using EnvDTE80;

using Task = System.Threading.Tasks.Task;


namespace Gipper
{
	/// <summary>
	/// Base class for Gipper's package: an <see cref="AsyncPackage"/>, so Visual Studio can load it
	/// on a background thread, with helpers for registering commands and tool windows.
	/// </summary>
	public abstract class Package43 : AsyncPackage
	{
		// static fields
		static private DTE2 _dte;

		// fields
		private OleMenuCommandService _menuCommandService;


		// static properties
		static public DTE2 Dte
		{
			get
			{
				ThreadHelper.ThrowIfNotOnUIThread();

				if(_dte == null)
					_dte = (DTE2) Package.GetGlobalService(typeof(DTE));

				return _dte;
			}
		}


		// AsyncPackage methods
		protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
		{
			await base.InitializeAsync(cancellationToken, progress);

			// Fetch the menu command service while still allowed off the UI thread.
			_menuCommandService = await GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService
				?? throw new InvalidOperationException("Visual Studio did not provide the menu command service.");
		}


		// protected methods
		protected void AddCommand(uint cmdId, GipperCommand command)
		{
			CommandID commandId = new CommandID(GuidList.guidGipperPackageCmdSet, (int) cmdId);
			MenuCommand menuCommand = new MenuCommand(
				(sender, e) =>
				{
					command.Execute();
				},
				commandId
			);
			_menuCommandService.AddCommand(menuCommand);
		}

		protected void AddToolWindow(uint cmdId, Type toolWindowPaneType, Action<ToolWindowPane> afterShow = null)
		{
			CommandID commandId = new CommandID(GuidList.guidGipperPackageCmdSet, (int) cmdId);
			MenuCommand menuCommand = new MenuCommand(
				(sender, e) =>
				{
					ThreadHelper.ThrowIfNotOnUIThread();

					ToolWindowPane pane = FindToolWindow(
						toolWindowPaneType,
						0, // the first, and only, instance of this tool window
						true	// if there are no instances of this tool window, create a new one now
					);
					IVsWindowFrame frame = (IVsWindowFrame) pane.Frame;
					ErrorHandler.ThrowOnFailure(frame.Show());
					afterShow?.Invoke(pane);
				},
				commandId
			);
			_menuCommandService.AddCommand(menuCommand);
		}
	}
}
