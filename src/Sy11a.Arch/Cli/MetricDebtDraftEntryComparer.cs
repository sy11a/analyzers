namespace Sy11a.Arch.Cli;

// Ordinal sort by project, then by symbol. The merge emits the new
// `metric_debt` list in this order; `init` uses the same comparator
// implicitly via the dictionary it iterates. Centralising it here
// keeps the two paths identical.
internal sealed class MetricDebtDraftEntryComparer : IComparer<MetricDebtDraftEntry>
{
    public static MetricDebtDraftEntryComparer Instance { get; } = new();

    public int Compare(MetricDebtDraftEntry? x, MetricDebtDraftEntry? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        int projectCmp = string.CompareOrdinal(x.Project, y.Project);
        return projectCmp is not 0 ? projectCmp : string.CompareOrdinal(x.Symbol, y.Symbol);
    }
}
