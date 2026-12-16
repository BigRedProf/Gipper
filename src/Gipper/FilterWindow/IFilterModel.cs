using System;
using System.Collections.Generic;

namespace Gipper.FilterWindow
{
	/// <summary>
	/// What a <see cref="FilterWindowControl"/> lists and how: the items, how a query matches them, and what
	/// opening one means. The control owns the keyboard, the list and the timing of filtering.
	/// </summary>
	internal interface IFilterModel
	{
		/// <summary>
		/// The current items, as one immutable snapshot: a new object whenever the items change. Passed back to
		/// <see cref="Match"/>.
		/// </summary>
		object Snapshot { get; }

		/// <summary>How many items <see cref="Snapshot"/> holds.</summary>
		int Count { get; }

		/// <summary>Raised on the UI thread when <see cref="Snapshot"/> changes.</summary>
		event EventHandler SnapshotChanged;

		/// <summary>Whether items are being (re)gathered right now.</summary>
		bool IsListing { get; }

		/// <summary>Raised on the UI thread when <see cref="IsListing"/> changes.</summary>
		event EventHandler IsListingChanged;

		/// <summary>The plural noun for the status line, such as "files".</summary>
		string ItemNoun { get; }

		/// <summary>Extra status detail for the tooltip (such as how long listing took), or null.</summary>
		string StatusDetail { get; }

		/// <summary>
		/// Matches <paramref name="query"/> against the snapshot, or only against the items of
		/// <paramref name="refineFrom"/> when given. Ranked best first. Called on a background thread.
		/// </summary>
		IReadOnlyList<IListEntry> Match(string query, object snapshot, IReadOnlyList<IListEntry> refineFrom);

		/// <summary>
		/// Whether every match of <paramref name="query"/> is among the matches of <paramref name="previousQuery"/>,
		/// so that filtering can refine the shown matches instead of starting over.
		/// </summary>
		bool CanRefine(string previousQuery, string query);

		/// <summary>Identifies an entry across snapshots, to keep the selection when items change.</summary>
		string GetKey(IListEntry entry);

		/// <summary>
		/// Opens the entry (a file, a symbol's definition). With <paramref name="stayHere"/> false the editor takes
		/// the keyboard. Returns an error message, or null on success. UI thread.
		/// </summary>
		string Open(IListEntry entry, bool stayHere);

		/// <summary>Told about every query change, on the UI thread (for a live search alongside the filter).</summary>
		void OnQueryChanged(string query);

		/// <summary>
		/// The key of the entry to keep selected while the filter is empty (the member the caret is in), or null for
		/// none.
		/// </summary>
		string CurrentKey { get; }

		/// <summary>Raised on the UI thread when <see cref="CurrentKey"/> changes.</summary>
		event EventHandler CurrentKeyChanged;
	}
}
