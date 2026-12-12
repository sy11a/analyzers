using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture;
using Sy11a.Metrics;

namespace Sy11a.Arch.Cli;

// One metric_debt entry per (project, symbol) with all its failing
// metrics aggregated. Test projects are included (case 0004 Shape 4
// step 6); dependency rules skip them, metrics apply. Generated-code
// symbols are skipped, matching CA1501/1502/1505/1506 (case 0003 R-050).
internal static class MetricDebtBuilder
{
    public static IReadOnlyList<MetricDebtDraftEntry> Collect(LoadedSolution loaded, string? repositoryRoot, CancellationToken cancellationToken)
    {
        List<MetricEntry> entries = [];
        Dictionary<(string Project, string Symbol), int> index = [];

        foreach ((string project, string id, MetricFinding finding) in EnumerateFilteredFindings(
            loaded,
            projectFilter: null,
            root => MetricEvaluator.Evaluate(root, []),
            repositoryRoot,
            cancellationToken))
        {
            if (finding.Kind is not MetricFindingKind.OverThreshold)
            {
                continue;
            }

            (string Project, string Symbol) key = (project, id);
            if (!index.TryGetValue(key, out int entryIndex))
            {
                entryIndex = entries.Count;
                index.Add(key, entryIndex);
                entries.Add(new MetricEntry(project, id, [with(global::System.StringComparer.Ordinal)]));
            }

            entries[entryIndex].Metrics[finding.Key] = finding.Value;
        }

        entries.Sort(static (a, b) =>
        {
            int projectCmp = string.CompareOrdinal(a.Project, b.Project);
            return projectCmp is not 0 ? projectCmp : string.CompareOrdinal(a.Symbol, b.Symbol);
        });

        return [.. entries.Select(e => Materialize(e))];
    }

    // Walks `loaded.Projects` (filtered by `projectFilter` when non-null),
    // computes `CodeMetricData` for each, runs `evaluate`, and yields the
    // (project, documentationId, finding) tuples that survive
    // `TryGetDocumentationId`. The project loop and the metrics evaluation
    // live here once; `Collect` (debt) and `MetricWatchBuilder.Watch`
    // (the pack's watch section) only handle the resulting stream.
    // `repositoryRoot` is the repository the measurement belongs to: the
    // depth of inheritance stops at the first base from outside it, the
    // same rule the analyzer applies (the analyzer takes the root from the
    // manifest's directory). It is null when the caller does not know it:
    // the boundary is then unknown and every base is walked, as before the
    // boundary existed.
    internal static IEnumerable<(string Project, string DocumentationId, MetricFinding Finding)> EnumerateFilteredFindings(
        LoadedSolution loaded,
        IReadOnlySet<string>? projectFilter,
        Func<CodeMetricData, ImmutableArray<MetricFinding>> evaluate,
        string? repositoryRoot,
        CancellationToken cancellationToken)
    {
        // The boundary scope of the run, created once.
        RepositoryBoundaryScope? boundary = RepositoryBoundaryScope.For(repositoryRoot);
        foreach (LoadedProject project in loaded.Projects)
        {
            if (projectFilter?.Contains(project.AssemblyName) is false)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            AnalyzerConfigOptionsProvider? provider = HandWrittenCode.GetProvider(loaded, project);
            CodeMetricData root = RepositoryBoundaryScope.Measure(boundary, project.Compilation, cancellationToken);
            foreach (MetricFinding finding in evaluate(root))
            {
                if (finding.Symbol is null
                    || !TryGetDocumentationId(finding.Symbol, provider, cancellationToken, out string id))
                {
                    continue;
                }

                yield return (project.AssemblyName, id, finding);
            }
        }
    }

    internal static bool TryGetDocumentationId(ISymbol symbol, AnalyzerConfigOptionsProvider? provider, CancellationToken cancellationToken, out string id)
    {
        id = string.Empty;
        string? documentationId = symbol.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(documentationId) || documentationId.Length < 2 || documentationId[1] is not ':')
        {
            return false;
        }

        if (documentationId[0] is not ('T' or 'M' or 'P' or 'E' or 'F'))
        {
            return false;
        }

        if (!HandWrittenCode.HasLocation(symbol, provider, cancellationToken))
        {
            return false;
        }

        id = documentationId;
        return true;
    }

    private static MetricDebtDraftEntry Materialize(MetricEntry entry)
    {
        return new MetricDebtDraftEntry(
            entry.Project,
            entry.Symbol,
            GetOrNull(entry.Metrics, "cyclomatic_complexity"),
            GetOrNull(entry.Metrics, "maintainability_index"),
            GetOrNull(entry.Metrics, "class_coupling"),
            GetOrNull(entry.Metrics, "depth_of_inheritance"));
    }

    private static int? GetOrNull(Dictionary<string, int> metrics, string key)
        => metrics.TryGetValue(key, out int value) ? value : null;

    private sealed class MetricEntry
    {
        public MetricEntry(string project, string symbol, Dictionary<string, int> metrics)
        {
            Project = project;
            Symbol = symbol;
            Metrics = metrics;
        }

        public string Project { get; }

        public string Symbol { get; }

        public Dictionary<string, int> Metrics { get; }
    }
}
