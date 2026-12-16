using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Gipper.FilterWindow;

using Microsoft.VisualStudio.Language.NavigateTo.Interfaces;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;

using Task = System.Threading.Tasks.Task;

namespace Gipper.UniversalSymbols
{
	/// <summary>Universal Symbols' list: every symbol in the solution, matched by <see cref="SymbolMatcher"/>.</summary>
	internal sealed class UniversalSymbolsModel : IFilterModel
	{
		#region fields
		// Typing pauses this long before Visual Studio is asked about the query directly.
		private static readonly TimeSpan LiveSearchDelay = TimeSpan.FromMilliseconds(250);

		private readonly SymbolIndex _index;
		private readonly JoinableTaskFactory _joinableTaskFactory;
		private int _queryVersion;

		// The unfiltered list for one snapshot. Read and written on background threads; replaced whole.
		private volatile Tuple<object, IReadOnlyList<IListEntry>> _all;
		#endregion

		#region constructors
		public UniversalSymbolsModel(SymbolIndex index, JoinableTaskFactory joinableTaskFactory)
		{
			_index = index;
			_joinableTaskFactory = joinableTaskFactory;
			_index.SnapshotChanged += (sender, e) => SnapshotChanged?.Invoke(this, EventArgs.Empty);
			_index.IsListingChanged += (sender, e) => IsListingChanged?.Invoke(this, EventArgs.Empty);
		}
		#endregion

		#region IFilterModel
		public object Snapshot => _index.Snapshot;
		public int Count => _index.Snapshot.Count;
		public event EventHandler SnapshotChanged;
		public bool IsListing => _index.IsListing;
		public event EventHandler IsListingChanged;
		public string ItemNoun => "symbols";

		public string StatusDetail
		{
			get
			{
				var parts = new List<string>();
				if(_index.LastFullListingTime > TimeSpan.Zero)
					parts.Add($"last full listing took {_index.LastFullListingTime.TotalSeconds:N0} s");
				if(_index.LastIncompleteReason != null)
					parts.Add($"Visual Studio's results were incomplete ({_index.LastIncompleteReason}); retrying");
				return parts.Count > 0 ? string.Join("; ", parts) : null;
			}
		}

		public IReadOnlyList<IListEntry> Match(string query, object snapshot, IReadOnlyList<IListEntry> refineFrom)
		{
			// The window opens with an empty filter, which sorts every symbol (about 0.2 s on 80,000); keep that.
			if(string.IsNullOrWhiteSpace(query))
			{
				var all = _all;
				if(all != null && ReferenceEquals(all.Item1, snapshot))
					return all.Item2;
				IReadOnlyList<IListEntry> sorted = SymbolMatcher.Match(query, (IReadOnlyList<SymbolEntry>) snapshot);
				_all = Tuple.Create(snapshot, sorted);
				return sorted;
			}

			IEnumerable<SymbolEntry> symbols = refineFrom != null
				? refineFrom.Cast<SymbolMatch>().Select(match => match.Symbol)
				: (IReadOnlyList<SymbolEntry>) snapshot;
			return SymbolMatcher.Match(query, symbols);
		}

		// Every term must match, so adding characters or terms only narrows.
		public bool CanRefine(string previousQuery, string query) => query.StartsWith(previousQuery, StringComparison.Ordinal);

		public string GetKey(IListEntry entry) => ((SymbolMatch) entry).Symbol.Key;

		public string Open(IListEntry entry, bool stayHere)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			SymbolEntry symbol = ((SymbolMatch) entry).Symbol;
			if(!(symbol.Handle is INavigateToItemDisplay display))
				return $"Cannot go to {symbol.Name}";

			try
			{
				display.NavigateTo();
				return null;
			}
			catch(Exception ex)
			{
				return $"Could not go to {symbol.Name}: {ex.Message}";
			}
		}

		public void OnQueryChanged(string query)
		{
			ThreadHelper.ThrowIfNotOnUIThread();
			int version = ++_queryVersion;
			_ = _joinableTaskFactory.RunAsync(async () =>
			{
				await Task.Delay(LiveSearchDelay);
				await _joinableTaskFactory.SwitchToMainThreadAsync();
				if(version == _queryVersion)
					_index.SearchLive(query);
			});
		}

		// No entry follows the editor here.
		public string CurrentKey => null;
		public event EventHandler CurrentKeyChanged { add { } remove { } }
		#endregion
	}
}
