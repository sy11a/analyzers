using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Suppressors;

/// <summary>
/// The one suppression pipeline of the SYS suppressors (#987): a guard on the
/// suppressed id, the suppressor's own filter, the candidates and the report.
/// A suppressor names its descriptors and the node kind it judges, and
/// supplies the filter; everything else runs here, once. A suppressor with
/// several descriptors (one per suppressed id, the same suppressor id) judges
/// every finding of those ids with the one filter.
/// </summary>
/// <typeparam name="TNode">The node kind the suppressor judges: the nearest
/// node of this kind around a finding is its candidate.</typeparam>
public abstract class PolicySuppressor<TNode> : DiagnosticSuppressor
    where TNode : SyntaxNode
{
    private readonly ImmutableArray<SuppressionDescriptor> _rules;

    // Only this assembly derives from the base: it is no extension point.
    private protected PolicySuppressor(params SuppressionDescriptor[] rules) => _rules = [.. rules];

    /// <inheritdoc/>
    public sealed override ImmutableArray<SuppressionDescriptor> SupportedSuppressions => _rules;

    /// <inheritdoc/>
    public sealed override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        if (!ContainsAnyId(context.ReportedDiagnostics))
        {
            return;
        }

        // No filter (the framework types are absent or untrusted) keeps
        // every finding: fail closed.
        Func<SuppressionCandidate<TNode>, bool>? suppresses = CreateFilter(context);
        if (suppresses is null)
        {
            return;
        }

        foreach (SuppressionDescriptor rule in _rules)
        {
            foreach (SuppressionCandidate<TNode> candidate in Candidates(context, rule.SuppressedDiagnosticId))
            {
                if (suppresses(candidate))
                {
                    context.ReportSuppression(Suppression.Create(rule, candidate.Diagnostic));
                }
            }
        }
    }

    // The one per-suppressor step: resolve the framework types once and
    // return the predicate over them, or null to suppress nothing.
    private protected abstract Func<SuppressionCandidate<TNode>, bool>? CreateFilter(SuppressionAnalysisContext context);

    private bool ContainsAnyId(ImmutableArray<Diagnostic> diagnostics)
    {
        foreach (Diagnostic diagnostic in diagnostics)
        {
            foreach (SuppressionDescriptor rule in _rules)
            {
                if (diagnostic.Id == rule.SuppressedDiagnosticId)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The reported diagnostics of the id, each with the nearest node of the
    // judged kind; a diagnostic without a source tree or without such a node
    // is never a candidate.
    private static IEnumerable<SuppressionCandidate<TNode>> Candidates(SuppressionAnalysisContext context, string id)
    {
        foreach (Diagnostic diagnostic in context.ReportedDiagnostics)
        {
            if (diagnostic.Id != id || diagnostic.Location.SourceTree is not { } tree)
            {
                continue;
            }

            TNode? node = tree.GetRoot(context.CancellationToken)
                .FindNode(diagnostic.Location.SourceSpan)
                .FirstAncestorOrSelf<TNode>();
            if (node is null)
            {
                continue;
            }

            yield return new SuppressionCandidate<TNode>(diagnostic, node, context.GetSemanticModel(tree));
        }
    }
}
