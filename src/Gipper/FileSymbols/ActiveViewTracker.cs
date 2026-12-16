using System;
using System.ComponentModel.Composition;

using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace Gipper.FileSymbols
{
	/// <summary>
	/// Knows which document editor had the keyboard last: the file File Symbols lists. Focus moving to a tool window
	/// (File Symbols itself) does not change it.
	/// </summary>
	[Export(typeof(IWpfTextViewCreationListener))]
	[ContentType("text")]
	[TextViewRole(PredefinedTextViewRoles.Document)]
	internal sealed class ActiveViewTracker : IWpfTextViewCreationListener
	{
		#region fields
		// Peek Definition's inline editor is a document view too, but belongs to the editor around it.
		private const string PeekRole = "EMBEDDED_PEEK_TEXT_VIEW";
		#endregion

		#region events
		/// <summary>Raised on the UI thread when <see cref="ActiveView"/> changes.</summary>
		public static event EventHandler ActiveViewChanged;
		#endregion

		#region properties
		/// <summary>The document editor focused last, or null once it closes.</summary>
		public static IWpfTextView ActiveView { get; private set; }
		#endregion

		#region methods
		/// <summary>Makes a view active (e.g. the one open before this tracker saw any focus change).</summary>
		public static void SetActiveView(IWpfTextView view)
		{
			if(view != null && (view.IsClosed || view.Roles.Contains(PeekRole)))
				return;
			if(ReferenceEquals(view, ActiveView))
				return;
			ActiveView = view;
			ActiveViewChanged?.Invoke(null, EventArgs.Empty);
		}
		#endregion

		#region IWpfTextViewCreationListener
		public void TextViewCreated(IWpfTextView textView)
		{
			if(textView.Roles.Contains(PeekRole))
				return;

			textView.GotAggregateFocus += (sender, e) => SetActiveView(textView);
			textView.Closed += (sender, e) =>
			{
				if(ReferenceEquals(ActiveView, textView))
				{
					ActiveView = null;
					ActiveViewChanged?.Invoke(null, EventArgs.Empty);
				}
			};
			if(textView.HasAggregateFocus)
				SetActiveView(textView);
		}
		#endregion
	}
}
