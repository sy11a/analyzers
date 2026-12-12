using Sy11a.Analyzers.Architecture;

namespace Sy11a.Arch.Cli;

// Section 4 of the pack, "Metrics" (case 0005 R-002 item 4): the (symbol,
// metric) pairs of the touched files whose value has crossed
// `PackPolicy.MetricWatchShare` of its threshold. Over-threshold values are
// kept too — they are at 100 %, which is above the watch line.
//
// Per project of the touched set, computes `CodeMetricData` over the
// project's compilation, runs `MetricEvaluator.Watch`, filters findings
// through the same `MetricDebtBuilder.TryGetDocumentationId` shape
// `Collect` uses (hand-written-code symbol, valid doc id), and yields the
// surviving ones as plain `Entry` records. The per-project loop and the
// metrics computation are shared with `MetricDebtBuilder.Collect`
// through `MetricDebtBuilder.EnumerateFilteredFindings`: the only thing
// this type does differently is the evaluator (`Watch` vs `Evaluate`) and
// the returned shape. `repositoryRoot` is the repository the measurement
// belongs to: the depth of inheritance stops at the first base from
// outside it, the same rule the analyzer applies. It is null when the
// caller does not know it: the boundary is then unknown and every base is
// walked, as before the boundary existed.
internal static class MetricWatchBuilder
{
    internal sealed record Entry(string Project, string DocumentationId, string Key, int Value, int Threshold);

    public static IReadOnlyList<Entry> Watch(
        LoadedSolution loaded,
        IReadOnlySet<string> projectFilter,
        double share,
        string? repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(projectFilter);

        List<Entry> entries = [];
        foreach ((string project, string id, MetricFinding finding) in MetricDebtBuilder.EnumerateFilteredFindings(
            loaded,
            projectFilter,
            root => MetricEvaluator.Watch(root, share),
            repositoryRoot,
            cancellationToken))
        {
            entries.Add(new Entry(project, id, finding.Key, finding.Value, finding.Threshold));
        }

        return entries;
    }
}