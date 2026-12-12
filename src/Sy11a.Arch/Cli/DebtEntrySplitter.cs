using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// Splits the manifest's `metric_debt` into "belongs to a loaded
// project" and "no project loaded for it". The first group drives
// the merge; the second is reported as `not measured` and copied
// through unchanged.
internal static class DebtEntrySplitter
{
    public static DebtSplitEntries Split(
        ArchitectureManifest manifest,
        IReadOnlyDictionary<string, LoadedProject> projectsByAssembly)
    {
        Dictionary<string, List<MetricDebtEntry>> loadedByProject = [with(StringComparer.Ordinal)];
        List<MetricDebtEntry> notLoaded = [];
        foreach (MetricDebtEntry entry in manifest.MetricDebt)
        {
            if (projectsByAssembly.ContainsKey(entry.Project))
            {
                if (!loadedByProject.TryGetValue(entry.Project, out List<MetricDebtEntry>? list))
                {
                    list = [];
                    loadedByProject[entry.Project] = list;
                }

                list.Add(entry);
            }
            else
            {
                notLoaded.Add(entry);
            }
        }

        return new DebtSplitEntries(loadedByProject, notLoaded);
    }
}
