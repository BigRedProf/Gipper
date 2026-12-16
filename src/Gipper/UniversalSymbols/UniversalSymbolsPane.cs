using System;
using System.Runtime.InteropServices;

using Gipper.FilterWindow;

using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;

namespace Gipper.UniversalSymbols
{
	/// <summary>
	/// Universal Symbols: every symbol in the solution, filtered as you type; Enter goes to the definition. A popup:
	/// it hides itself after Enter, on Esc and when it loses focus. See docs/universal-symbols.md.
	/// </summary>
	[Guid("C7A3E6B2-58D4-4F0B-9A6E-2D1F7B3C8E41")]
	public sealed class UniversalSymbolsPane : ToolWindowPane
	{
		#region fields
		private SymbolIndex _index;
		private FilterWindowControl _control;
		#endregion

		#region constructors
		public UniversalSymbolsPane()
			: base(null)
		{
			Caption = "Universal Symbols";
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
			_index = new SymbolIndex(joinableTaskFactory);
			_control = new FilterWindowControl(new UniversalSymbolsModel(_index, joinableTaskFactory), joinableTaskFactory,
				() => Frame as IVsWindowFrame, isPopup: true);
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
