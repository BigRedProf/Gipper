using System;
using System.Runtime.InteropServices;

using Gipper.FilterWindow;

using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;

namespace Gipper.FileSymbols
{
	/// <summary>
	/// File Symbols: the types and members of the file being edited, filtered as you type; Enter goes to one. Docked
	/// and meant to stay open: with an empty filter it keeps the member the caret is in selected. See
	/// docs/file-symbols.md.
	/// </summary>
	[Guid("7C741971-9AE3-4286-A0BA-BD1F597CBCB0")]
	public sealed class FileSymbolsPane : ToolWindowPane
	{
		#region fields
		private FileSymbolsModel _model;
		private FilterWindowControl _control;
		#endregion

		#region constructors
		public FileSymbolsPane()
			: base(null)
		{
			Caption = "File Symbols";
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

			JoinableTaskFactory joinableTaskFactory = (Package as AsyncPackage)?.JoinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;
			_model = new FileSymbolsModel(joinableTaskFactory);
			_control = new FilterWindowControl(_model, joinableTaskFactory, () => Frame as IVsWindowFrame, isPopup: false);
			Content = _control;
		}

		protected override void Dispose(bool disposing)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			if(disposing && _model != null)
			{
				_model.Dispose();
				_model = null;
			}
			base.Dispose(disposing);
		}
		#endregion
	}
}
