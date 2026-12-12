using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// The manifest's `metric_debt` entries, split by whether the
// project the entry belongs to is loaded. `LoadedByProject` drives
// the merge; `NotLoaded` is reported as `not measured` and
// re-emitted unchanged.
internal sealed record DebtSplitEntries(
    Dictionary<string, List<MetricDebtEntry>> LoadedByProject,
    List<MetricDebtEntry> NotLoaded);
