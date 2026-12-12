using System.Globalization;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 4 of the pack, "Metrics" (case 0005 R-002 item 4): every
// (symbol, metric) of the touched set whose value is at or past the
// 80 % line of its threshold. The metrics computation itself lives in
// `MetricWatchBuilder` (next to `MetricDebtBuilder`, both in `ArchCli`)
// so this section just renders the records the helper returns.
//
//   - project filter: `TouchedSet.TouchedProjectNames` (the projects of
//     the touched files, `project.AssemblyName`); symbols without a
//     hand-written location and symbols outside the touched set's
//     documentation-id whitelist are dropped inside the helper.
//   - item line: `- <doc id> (<project>): <metric key> <value> / <threshold>`;
//     the threshold comes from the finding itself (`MetricFinding.Threshold`).
//   - item name: `metric/<project>/<doc id>/<key>`, the same shape the
//     "Debt" section uses for its per-symbol metric items.
//
// Sort: project ordinal, then doc id ordinal, then metric key ordinal —
// the comparer can use `Name` directly because it already starts with
// the project, id and key in that order.
//
// In profile mode (case 0006, R-062) only cyclomatic complexity is
// gating; the maintainability index, class coupling and depth of
// inheritance items get the ` (report only)` suffix, with the same
// metric keys today and the same ordinal sort. `profileMode: false`
// keeps the lines byte-identical to today.
//
// `repositoryRoot` is the repository the measurement belongs to: the depth
// of inheritance stops at the first base from outside it, the same rule
// the analyzer applies.
internal static class MetricsSectionBuilder
{
    private const string ReportOnlySuffix = " (report only)";

    private static readonly StringComparer _ordinal = StringComparer.Ordinal;

    public static PackSection Build(
        TouchedSet touched,
        LoadedSolution loaded,
        bool profileMode,
        string? repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(touched);
        ArgumentNullException.ThrowIfNull(loaded);

        if (touched.TouchedSymbolIds.Count is 0 || touched.TouchedProjectNames.Count is 0)
        {
            return new PackSection("Metrics", []);
        }

        IReadOnlyList<MetricWatchBuilder.Entry> watched = MetricWatchBuilder.Watch(
            loaded,
            touched.TouchedProjectNames,
            PackPolicy.MetricWatchShare,
            repositoryRoot,
            cancellationToken);

        List<PackItem> items = [];
        foreach (MetricWatchBuilder.Entry entry in watched)
        {
            if (!touched.TouchedSymbolIds.Contains(entry.DocumentationId))
            {
                continue;
            }

            items.Add(new PackItem(
                FormatName(entry.Project, entry.DocumentationId, entry.Key),
                FormatItem(entry.Project, entry.DocumentationId, entry, profileMode)));
        }

        items.Sort(static (a, b) => _ordinal.Compare(a.Name, b.Name));
        return new PackSection("Metrics", items);
    }

    private static string FormatItem(string project, string docId, MetricWatchBuilder.Entry entry, bool profileMode)
    {
        string suffix = profileMode && IsReportOnly(entry.Key) ? ReportOnlySuffix : string.Empty;
        return "- " + docId + " (" + project + "): " + entry.Key + suffix + " "
            + entry.Value.ToString(CultureInfo.InvariantCulture) + " / "
            + entry.Threshold.ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatName(string project, string docId, string key)
        => "metric/" + project + "/" + docId + "/" + key;

    // The three metric keys that 0006 R-062 marks report-only in
    // profile mode; `cyclomatic_complexity` stays gating and gets no
    // suffix. The names match `MetricEvaluator.Keys`.
    private static bool IsReportOnly(string key) =>
        key is "maintainability_index" or "class_coupling" or "depth_of_inheritance";
}