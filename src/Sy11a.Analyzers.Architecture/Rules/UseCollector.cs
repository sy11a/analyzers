using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Architecture.Rules;

// Per-compilation sink for everything DependencyAnalyzer sees while walking uses
// (0003 "Which uses count"). SYA0003 and SYA0004 are decided from this data at
// compilation end; nothing here is shared between compilations.
public sealed class UseCollector
{
    private readonly object _gate = new();
    private readonly HashSet<string> _sourceNamespaces = [with(StringComparer.Ordinal)];
    private readonly Dictionary<(string From, string To), EdgeUse> _edges = [];
    // Edges with at least one use whose decision was not debt-only; the rest
    // of an edge's uses do not matter, one such use keeps the edge uncovered.
    private readonly HashSet<(string From, string To)> _notDebtOnlyEdges = [];

    public void AddSourceNamespace(string sourceNamespace)
    {
        lock (_gate)
        {
            _ = _sourceNamespaces.Add(sourceNamespace ?? string.Empty);
        }
    }

    public void AddEdge(string sourceNamespace, string targetNamespace, Location location, bool isDebtOnly)
    {
        string from = sourceNamespace ?? string.Empty;
        string to = targetNamespace ?? string.Empty;
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return;
        }

        string filePath = location.SourceTree?.FilePath ?? string.Empty;
        int position = location.SourceSpan.Start;
        lock (_gate)
        {
            if (!isDebtOnly)
            {
                _ = _notDebtOnlyEdges.Add((from, to));
            }

            if (_edges.TryGetValue((from, to), out EdgeUse existing)
                && (string.CompareOrdinal(existing.FilePath, filePath) < 0
                    || (string.Equals(existing.FilePath, filePath, StringComparison.Ordinal) && existing.Position <= position)))
            {
                return;
            }

            _edges[(from, to)] = new EdgeUse(from, to, filePath, position, location);
        }
    }

    public ImmutableArray<string> SourceNamespaces
    {
        get
        {
            lock (_gate)
            {
                return [.. _sourceNamespaces];
            }
        }
    }

    public ImmutableArray<EdgeUse> EdgeUses
    {
        get
        {
            lock (_gate)
            {
                return [.. _edges.Values];
            }
        }
    }

    // True when every recorded use of the (from, to) edge was debt-only
    // (0006 R-052). An edge with no recorded uses is vacuously covered;
    // callers walk `EdgeUses`, so the case does not arise there.
    public bool IsEdgeDebtOnly(string from, string to)
    {
        lock (_gate)
        {
            return !_notDebtOnlyEdges.Contains((from ?? string.Empty, to ?? string.Empty));
        }
    }
}
