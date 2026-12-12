using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// Pure merge (case 0004 R-066 to R-068). Input: the manifest's metric
// debt entries, split into the entries that belong to a loaded project
// and the entries that do not, and the evaluator's findings for the
// loaded projects. Output: the new `metric_debt` entry list and the
// report rows. The merge drives every decision off the evaluator's
// finding kind, never by comparing values itself: the kind already
// says which side of the threshold the value is on, the recorded
// debt's direction is in the manifest, and the rule table decides
// which direction is "worse". For maintainability index, lower is
// worse; for the other three, higher is. The evaluator's `IsWorse`
// handles that, so this class only has to react to the result.
internal static class DebtMerge
{
    public static DebtMergeOutcome Merge(
        IReadOnlyList<ProjectInputs> loaded,
        IReadOnlyList<MetricDebtEntry> notLoaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(notLoaded);

        Dictionary<ProjectSymbol, MutableEntry> byProjectSymbol = BuildEntryIndex(loaded);
        ReportBuckets buckets = new();
        ApplyFindings(loaded, byProjectSymbol, buckets);
        AddNotMeasured(notLoaded, byProjectSymbol, buckets);
        IReadOnlyList<MetricDebtDraftEntry> merged = MaterializeSorted(byProjectSymbol);

        return new DebtMergeOutcome(
            merged,
            new DebtReport(
                [],
                buckets.WouldAdd,
                buckets.Regressed,
                buckets.Reduced,
                buckets.Paid,
                buckets.PaidNotApplicable,
                buckets.NotMeasured));
    }

    private static Dictionary<ProjectSymbol, MutableEntry> BuildEntryIndex(IReadOnlyList<ProjectInputs> loaded)
    {
        Dictionary<ProjectSymbol, MutableEntry> byProjectSymbol = [with(ProjectSymbol.KeyComparer)];
        foreach (ProjectInputs project in loaded)
        {
            foreach (MetricDebtEntry entry in project.ManifestEntries)
            {
                ProjectSymbol key = new(entry.Project, entry.Symbol);
                if (!byProjectSymbol.TryGetValue(key, out MutableEntry? mutable))
                {
                    mutable = new MutableEntry(entry.Project, entry.Symbol);
                    byProjectSymbol[key] = mutable;
                }

                mutable.SetFromManifest(entry);
            }
        }

        return byProjectSymbol;
    }

    private static void ApplyFindings(
        IReadOnlyList<ProjectInputs> loaded,
        Dictionary<ProjectSymbol, MutableEntry> byProjectSymbol,
        ReportBuckets buckets)
    {
        foreach (ProjectInputs project in loaded)
        {
            foreach (MetricFinding finding in project.Findings)
            {
                if (KeyFor(project, finding) is not { } key)
                {
                    continue;
                }

                if (!byProjectSymbol.TryGetValue(key, out MutableEntry? mutable))
                {
                    mutable = new MutableEntry(key.Project, key.Symbol);
                    byProjectSymbol[key] = mutable;
                }

                ApplyFinding(mutable, finding, buckets);
            }
        }
    }

    private static IReadOnlyList<MetricDebtDraftEntry> MaterializeSorted(Dictionary<ProjectSymbol, MutableEntry> byProjectSymbol)
    {
        List<MetricDebtDraftEntry> merged = [];
        foreach (MutableEntry entry in byProjectSymbol.Values)
        {
            if (entry.HasAnyMetric)
            {
                merged.Add(entry.ToDraftEntry());
            }
        }

        merged.Sort(MetricDebtDraftEntryComparer.Instance);
        return merged;
    }

    private static void AddNotMeasured(
        IReadOnlyList<MetricDebtEntry> entries,
        Dictionary<ProjectSymbol, MutableEntry> byProjectSymbol,
        ReportBuckets buckets)
    {
        foreach (MetricDebtEntry entry in entries)
        {
            ProjectSymbol key = new(entry.Project, entry.Symbol);
            if (!byProjectSymbol.TryGetValue(key, out MutableEntry? mutable))
            {
                mutable = new MutableEntry(entry.Project, entry.Symbol);
                byProjectSymbol[key] = mutable;
            }

            mutable.SetFromManifest(entry);

            foreach (string metric in MetricEvaluator.Keys)
            {
                int? recorded = mutable.Get(metric);
                if (recorded is null)
                {
                    continue;
                }

                buckets.NotMeasured.Add(new DebtReportRow(
                    entry.Project,
                    entry.Symbol,
                    metric,
                    Value: null,
                    Threshold: null,
                    Recorded: recorded,
                    New: null));
            }
        }
    }

    private static ProjectSymbol? KeyFor(ProjectInputs project, MetricFinding finding)
    {
        if (finding.Entry is { } entry)
        {
            return new ProjectSymbol(entry.Project, entry.Symbol);
        }

        return TryGetNewEntryKey(project, finding) is { } key ? new ProjectSymbol(project.Project, key) : null;
    }

    private static string? TryGetNewEntryKey(ProjectInputs project, MetricFinding finding)
    {
        if (finding.Symbol is null)
        {
            return null;
        }

        return MetricDebtBuilder.TryGetDocumentationId(
            finding.Symbol,
            project.Provider,
            project.CancellationToken,
            out string id)
            ? id
            : null;
    }

    private static void ApplyFinding(MutableEntry mutable, MetricFinding finding, ReportBuckets buckets)
    {
        switch (finding.Kind)
        {
            case MetricFindingKind.OverThreshold:
                {
                    ApplyOverThreshold(mutable, finding, buckets);
                    break;
                }

            case MetricFindingKind.WorseThanDebt:
                {
                    ApplyWorseThanDebt(mutable, finding, buckets);
                    break;
                }

            case MetricFindingKind.DebtTooHigh:
                {
                    ApplyDebtTooHigh(mutable, finding, buckets);
                    break;
                }

            case MetricFindingKind.DebtWithinThreshold:
            case MetricFindingKind.DebtSymbolGone:
                {
                    ApplyPaid(mutable, finding, buckets);
                    break;
                }

            case MetricFindingKind.DebtNotApplicable:
                {
                    ApplyNotApplicable(mutable, finding, buckets);
                    break;
                }
        }
    }

    // The row shape shared by the `regressed`, `paid` and `would-add`
    // buckets: the current value against its threshold, with the
    // recorded value the merge read (the debt for `regressed`).
    private static DebtReportRow CurrentRow(MutableEntry mutable, MetricFinding finding, int? recorded)
    {
        return new DebtReportRow(
            mutable.Project,
            mutable.Symbol,
            finding.Key,
            Value: finding.Value,
            Threshold: finding.Threshold,
            Recorded: recorded,
            New: null);
    }

    private static void ApplyWorseThanDebt(MutableEntry mutable, MetricFinding finding, ReportBuckets buckets) =>
        buckets.Regressed.Add(CurrentRow(mutable, finding, finding.Debt));

    private static void ApplyDebtTooHigh(MutableEntry mutable, MetricFinding finding, ReportBuckets buckets)
    {
        int old = finding.Debt!.Value;
        int current = finding.Value;
        mutable.Set(finding.Key, current);
        buckets.Reduced.Add(new DebtReportRow(
            mutable.Project,
            mutable.Symbol,
            finding.Key,
            Value: null,
            Threshold: finding.Threshold,
            Recorded: old,
            New: current));
    }

    private static void ApplyPaid(MutableEntry mutable, MetricFinding finding, ReportBuckets buckets)
    {
        int? recorded = mutable.Get(finding.Key);
        mutable.Clear(finding.Key);
        buckets.Paid.Add(CurrentRow(mutable, finding, recorded));
    }

    private static void ApplyNotApplicable(MutableEntry mutable, MetricFinding finding, ReportBuckets buckets)
    {
        int? recorded = mutable.Get(finding.Key);
        mutable.Clear(finding.Key);
        buckets.PaidNotApplicable.Add(new DebtReportRow(
            mutable.Project,
            mutable.Symbol,
            finding.Key,
            Value: null,
            Threshold: null,
            Recorded: recorded,
            New: null));
    }

    private static void ApplyOverThreshold(MutableEntry mutable, MetricFinding finding, ReportBuckets buckets) =>
        buckets.WouldAdd.Add(CurrentRow(mutable, finding, mutable.Get(finding.Key)));
}