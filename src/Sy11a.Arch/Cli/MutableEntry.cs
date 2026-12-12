using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// Per-(project, symbol) accumulator the merge builds from the
// manifest's entries and the evaluator's findings. The four metric
// slots mirror `MetricDebtEntry`; the merge uses null for "no
// recorded debt for this metric", which is also the "metric cleared
// for being paid" state.
internal sealed class MutableEntry
{
    private readonly Dictionary<string, int?> _metrics = [with(StringComparer.Ordinal)];

    public MutableEntry(string project, string symbol)
    {
        Project = project;
        Symbol = symbol;
    }

    public string Project { get; }

    public string Symbol { get; }

    public bool HasAnyMetric => _metrics.Values.Any(v => v is not null);

    public int? Get(string metric) => _metrics.TryGetValue(metric, out int? value) ? value : null;

    public void Set(string metric, int value) => _metrics[metric] = value;

    public void Clear(string metric) => _metrics[metric] = null;

    public void SetFromManifest(MetricDebtEntry entry)
    {
        _metrics["cyclomatic_complexity"] = entry.CyclomaticComplexity;
        _metrics["maintainability_index"] = entry.MaintainabilityIndex;
        _metrics["class_coupling"] = entry.ClassCoupling;
        _metrics["depth_of_inheritance"] = entry.DepthOfInheritance;
    }

    public MetricDebtDraftEntry ToDraftEntry()
        => new(Project, Symbol, Get("cyclomatic_complexity"), Get("maintainability_index"), Get("class_coupling"), Get("depth_of_inheritance"));
}
