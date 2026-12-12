namespace Sy11a.Arch.Cli;

// What `debt` writes (the merged entry list) and what it reports
// (the report rows the operator reviews). Built once from the
// merge outcome and the `--add-new` flag: the entry list is the
// merge's list with the `would add` rows folded in when
// `--add-new` is set; the report's `added` section mirrors the
// `would add` list for visibility, and the report's `would add`
// is empty in that case.
internal static class DebtExecutionBuilder
{
    public static DebtExecution Build(DebtMergeOutcome merge, bool addNew)
    {
        IReadOnlyList<MetricDebtDraftEntry> entries = addNew
            ? WithAdded(merge.Entries, merge.Report.WouldAdd)
            : merge.Entries;
        DebtReport report = new(
            addNew ? merge.Report.WouldAdd : [],
            addNew ? [] : merge.Report.WouldAdd,
            merge.Report.Regressed,
            merge.Report.Reduced,
            merge.Report.Paid,
            merge.Report.PaidNotApplicable,
            merge.Report.NotMeasured);
        return new DebtExecution(entries, report);
    }

    private static IReadOnlyList<MetricDebtDraftEntry> WithAdded(
        IReadOnlyList<MetricDebtDraftEntry> merged,
        IReadOnlyList<DebtReportRow> wouldAdd)
    {
        if (wouldAdd.Count is 0)
        {
            return merged;
        }

        Dictionary<(string Project, string Symbol), MetricDebtDraftEntry> byKey = [];
        foreach (MetricDebtDraftEntry entry in merged)
        {
            byKey[(entry.Project, entry.Symbol)] = entry;
        }

        foreach (DebtReportRow row in wouldAdd)
        {
            (string Project, string Symbol) key = (row.Project, row.Symbol);
            int value = row.Value!.Value;
            if (!byKey.TryGetValue(key, out MetricDebtDraftEntry? existing))
            {
                byKey[key] = NewEntryFor(row, value);
                continue;
            }

            byKey[key] = UpdateExisting(existing, row.Metric, value);
        }

        List<MetricDebtDraftEntry> all = [.. byKey.Values];
        all.Sort(MetricDebtDraftEntryComparer.Instance);
        return all;
    }

    private static MetricDebtDraftEntry NewEntryFor(DebtReportRow row, int value)
    {
        return row.Metric switch
        {
            "cyclomatic_complexity" => new MetricDebtDraftEntry(row.Project, row.Symbol, CyclomaticComplexity: value, MaintainabilityIndex: null, ClassCoupling: null, DepthOfInheritance: null),
            "maintainability_index" => new MetricDebtDraftEntry(row.Project, row.Symbol, CyclomaticComplexity: null, MaintainabilityIndex: value, ClassCoupling: null, DepthOfInheritance: null),
            "class_coupling" => new MetricDebtDraftEntry(row.Project, row.Symbol, CyclomaticComplexity: null, MaintainabilityIndex: null, ClassCoupling: value, DepthOfInheritance: null),
            _ => new MetricDebtDraftEntry(row.Project, row.Symbol, CyclomaticComplexity: null, MaintainabilityIndex: null, ClassCoupling: null, DepthOfInheritance: value),
        };
    }

    private static MetricDebtDraftEntry UpdateExisting(MetricDebtDraftEntry existing, string metric, int value)
    {
        return metric switch
        {
            "cyclomatic_complexity" => existing with { CyclomaticComplexity = value },
            "maintainability_index" => existing with { MaintainabilityIndex = value },
            "class_coupling" => existing with { ClassCoupling = value },
            _ => existing with { DepthOfInheritance = value },
        };
    }
}