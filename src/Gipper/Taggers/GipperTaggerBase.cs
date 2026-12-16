using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Tagging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CSharp = Microsoft.CodeAnalysis.CSharp;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using Gipper.Taggers;

namespace Gipper._2015.Classifiers.GipperClassifier
{
	/// <summary>
	/// Base for Gipper's Roslyn-based syntax-styling tagger. Originally adapted from the semantic colorizer at
	/// https://github.com/hicknhack-software/semantic-colorizer.
	/// </summary>
	/// <remarks>
	/// The editor calls <see cref="GetTags"/> on the UI thread while it lays out lines, so that method must never
	/// wait for Roslyn: Roslyn may itself need the UI thread to build the semantic model, and waiting deadlocks
	/// Visual Studio. Instead the whole document is classified on a background thread, <see cref="GetTags"/> serves
	/// the most recent finished result (translated forward through any edits made since), and
	/// <see cref="TagsChanged"/> tells the editor to ask again when a newer result is ready.
	/// </remarks>
	internal abstract class GipperTaggerBase : ITagger<IClassificationTag>
	{
		// Pause after an edit before re-classifying, so typing does not start a full analysis per keystroke.
		private static readonly TimeSpan RecomputeDelay = TimeSpan.FromMilliseconds(150);

		private readonly ITextBuffer _buffer;
		private readonly object _gate = new object();

		// Most recent finished result. Replaced wholesale, never mutated, so readers need no lock.
		private volatile TagResult _latest;

		// The snapshot currently being classified, and how to cancel it. Guarded by _gate.
		private ITextSnapshot _pendingSnapshot;
		private CancellationTokenSource _pendingCancellation;

		public event EventHandler<SnapshotSpanEventArgs> TagsChanged;

		public GipperTaggerBase(ITextBuffer buffer, IClassificationTypeRegistryService registry)
		{
			_buffer = buffer;
		}

		public abstract IClassificationType GetClassificationType(ClassifierContext classifierContext);

		public IEnumerable<ITagSpan<IClassificationTag>> GetTags(NormalizedSnapshotSpanCollection spans)
		{
			if(spans.Count == 0)
				return Enumerable.Empty<ITagSpan<IClassificationTag>>();

			ITextSnapshot snapshot = spans[0].Snapshot;
			TagResult latest = _latest;

			if(latest == null || latest.Snapshot != snapshot)
				StartClassifying(snapshot);

			if(latest == null)
				return Enumerable.Empty<ITagSpan<IClassificationTag>>();

			return GetTagsFromResult(latest, snapshot, spans);
		}

		private static IEnumerable<ITagSpan<IClassificationTag>> GetTagsFromResult(
			TagResult result, ITextSnapshot snapshot, NormalizedSnapshotSpanCollection spans)
		{
			bool sameSnapshot = result.Snapshot == snapshot;

			foreach(ITagSpan<IClassificationTag> tag in result.Tags)
			{
				// Tags from an older snapshot are moved forward through the edits since, so styling stays in
				// place while the new classification is computed instead of flickering off on every keystroke.
				SnapshotSpan span = sameSnapshot ? tag.Span : tag.Span.TranslateTo(snapshot, SpanTrackingMode.EdgeExclusive);

				if(span.IsEmpty || !spans.IntersectsWith(span))
					continue;

				yield return sameSnapshot ? tag : new TagSpan<IClassificationTag>(span, tag.Tag);
			}
		}

		private void StartClassifying(ITextSnapshot snapshot)
		{
			CancellationToken cancellationToken;

			lock(_gate)
			{
				if(_pendingSnapshot == snapshot)
					return;

				_pendingCancellation?.Cancel();
				_pendingCancellation = new CancellationTokenSource();
				_pendingSnapshot = snapshot;
				cancellationToken = _pendingCancellation.Token;
			}

			// Task.Run moves all of the work, including Roslyn, off the UI thread.
			_ = Task.Run(async () =>
			{
				try
				{
					// Only delay re-classification after an edit; the first result should appear right away.
					if(_latest != null)
						await Task.Delay(RecomputeDelay, cancellationToken).ConfigureAwait(false);

					TagResult result = await ClassifyAsync(snapshot, cancellationToken).ConfigureAwait(false);
					if(result == null || cancellationToken.IsCancellationRequested)
						return;

					_latest = result;
					TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
				}
				catch(OperationCanceledException)
				{
					// A newer snapshot superseded this one.
				}
				catch(Exception ex)
				{
					Debug.WriteLine($"Gipper tagger failed to classify: {ex}");
				}
				finally
				{
					lock(_gate)
					{
						if(_pendingSnapshot == snapshot)
							_pendingSnapshot = null;
					}
				}
			}, cancellationToken);
		}

		private async Task<TagResult> ClassifyAsync(ITextSnapshot snapshot, CancellationToken cancellationToken)
		{
			Document document = snapshot.GetOpenDocumentInCurrentContextWithChanges();
			if(document == null)
			{
				// Not a Roslyn document (e.g. Razor .cshtml returns null).
				return null;
			}

			SemanticModel semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
			SyntaxNode syntaxRoot = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
			if(semanticModel == null || syntaxRoot == null)
				return null;

			IEnumerable<ClassifiedSpan> classifiedSpans = await Classifier.GetClassifiedSpansAsync(
				document, TextSpan.FromBounds(0, snapshot.Length), cancellationToken).ConfigureAwait(false);

			// ClassifierContext remembers the previous span, so spans must be visited in document order.
			var tags = new List<ITagSpan<IClassificationTag>>();
			var classifierContext = new ClassifierContext();
			foreach(ClassifiedSpan classifiedSpan in classifiedSpans.OrderBy(s => s.TextSpan.Start))
			{
				cancellationToken.ThrowIfCancellationRequested();

				SyntaxNode node = GetExpression(syntaxRoot.FindNode(classifiedSpan.TextSpan));
				ISymbol symbol = semanticModel.GetSymbolInfo(node, cancellationToken).Symbol
					?? semanticModel.GetDeclaredSymbol(node, cancellationToken);
				string text = snapshot.GetText(classifiedSpan.TextSpan);

				classifierContext.SetNextInfo(new ClassifiedSpanInfo(classifiedSpan, node, symbol, text));
				IClassificationType classificationType = GetClassificationType(classifierContext);
				if(classificationType != null)
					tags.Add(classifiedSpan.TextSpan.ToTagSpan(snapshot, classificationType));
			}

			return new TagResult(snapshot, tags);
		}

		private SyntaxNode GetExpression(SyntaxNode node)
		{
			if(node.CSharpKind() == CSharp.SyntaxKind.Argument)
			{
				return ((CSharp.Syntax.ArgumentSyntax) node).Expression;
			}
			else if(node.CSharpKind() == CSharp.SyntaxKind.AttributeArgument)
			{
				return ((CSharp.Syntax.AttributeArgumentSyntax) node).Expression;
			}
			else if(node.VbKind() == VB.SyntaxKind.SimpleArgument)
			{
				return ((VB.Syntax.SimpleArgumentSyntax) node).Expression;
			}
			return node;
		}

		/// <summary>The tags computed for one snapshot of the buffer.</summary>
		private sealed class TagResult
		{
			public TagResult(ITextSnapshot snapshot, IReadOnlyList<ITagSpan<IClassificationTag>> tags)
			{
				Snapshot = snapshot;
				Tags = tags;
			}

			public ITextSnapshot Snapshot { get; }
			public IReadOnlyList<ITagSpan<IClassificationTag>> Tags { get; }
		}
	}
}
