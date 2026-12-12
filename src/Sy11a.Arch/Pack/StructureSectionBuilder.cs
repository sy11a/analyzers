using System.Globalization;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 6 of the pack, "Structure" (case 0005 R-002 item 6, 0004
// R-030):
//   - Ca / Ce / I / D per touched project from `UseBasedMetrics`,
//     reusing the calculator the `check` report uses, with the project
//     rows only (modules are dropped);
//   - LCOM4 per touched type from `Lcom4Calculator`, scoped with
//     `allowedProjectPaths` so the calculator does not walk
//     unaffected projects and with `allowedTypeFullNames` so the
//     calculator's top-20 cut is taken over touched types only; the
//     type is matched by its `ToDisplayString()` (the form the
//     calculator reports), so the touched-set's
//     `AllDeclaredTypeFullNames` is the whitelist — the same set the
//     touched set already pre-computed once.
//
// Numbers use the invariant culture (the same rule
// `ArchReportSections.MetricRowCells` follows), so the pack stays
// locale-independent.
//
// A namespace-only argument has no touched file and therefore no
// touched project or type; this section is empty for it, and the
// heading is suppressed (`PackRenderer` skips sections whose
// `KeptCount` is 0).
internal static class StructureSectionBuilder
{
    private static readonly StringComparer _ordinal = StringComparer.Ordinal;

    public static PackSection Build(
        TouchedSet touched,
        ArchitectureManifest manifest,
        LoadedSolution loaded,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(touched);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(loaded);

        if (touched.Files.Count is 0)
        {
            return new PackSection("Structure", []);
        }

        UseBasedMetrics.Report allMetrics = UseBasedMetrics.Compute(
            loaded,
            manifest.Modules,
            cancellationToken);

        List<PackItem> projectItems = CollectProjectItems(allMetrics, loaded, touched.TouchedProjectNames);
        (List<PackItem> typeItems, PackItem? lcom4MoreItem) = CollectLcom4Items(
            touched,
            loaded,
            touched.TouchedProjectNames,
            cancellationToken);

        projectItems.Sort(static (a, b) => _ordinal.Compare(a.Name, b.Name));
        typeItems.Sort(static (a, b) => _ordinal.Compare(a.Name, b.Name));

        List<PackItem> items = [.. projectItems, .. typeItems];
        if (lcom4MoreItem is not null)
        {
            items.Add(lcom4MoreItem);
        }
        return new PackSection("Structure", items);
    }

    // One pass over the loaded projects: each project whose
    // `AssemblyName` is in `touched.TouchedProjectNames` is matched
    // against the same name in `metrics.Projects` (the calculator's
    // unit list). No dictionary is built, so duplicate project rows in
    // the calculator's report cannot overwrite one another.
    private static List<PackItem> CollectProjectItems(
        UseBasedMetrics.Report metrics,
        LoadedSolution loaded,
        IReadOnlySet<string> touchedProjects)
    {
        List<PackItem> items = [];
        foreach (LoadedProject project in loaded.Projects)
        {
            if (!touchedProjects.Contains(project.AssemblyName))
            {
                continue;
            }

            UseBasedMetrics.Row? row = FindRow(metrics.Projects, project.AssemblyName);
            if (row is null)
            {
                continue;
            }

            string name = "project/" + project.AssemblyName;
            string line = "- project " + project.AssemblyName + ": Ca "
                + row.Ca.ToString(CultureInfo.InvariantCulture) + ", Ce "
                + row.Ce.ToString(CultureInfo.InvariantCulture) + ", I "
                + FormatDouble(row.Instability) + ", D "
                + FormatDouble(row.Distance);
            items.Add(new PackItem(name, line));
        }

        return items;
    }

    private static UseBasedMetrics.Row? FindRow(IReadOnlyList<UseBasedMetrics.Row> rows, string unit)
    {
        foreach (UseBasedMetrics.Row row in rows)
        {
            if (string.Equals(row.Unit, unit, StringComparison.Ordinal))
            {
                return row;
            }
        }

        return null;
    }

    private static (List<PackItem> Items, PackItem? More) CollectLcom4Items(
        TouchedSet touched,
        LoadedSolution loaded,
        IReadOnlySet<string> touchedProjects,
        CancellationToken cancellationToken)
    {
        if (touched.AllDeclaredTypeFullNames.Count is 0)
        {
            return ([], null);
        }

        HashSet<string> allowedProjectPaths = BuildAllowedProjectPaths(touchedProjects, loaded);
        Lcom4Calculator.Report report = Lcom4Calculator.Compute(
            loaded,
            allowedProjectPaths,
            touched.AllDeclaredTypeFullNames,
            cancellationToken);
        List<PackItem> items = [];
        foreach (Lcom4Calculator.TypeResult result in report.Types)
        {
            string name = "lcom4/" + result.FullName;
            string line = "- type " + result.FullName + ": LCOM4 "
                + result.Lcom4.ToString(CultureInfo.InvariantCulture) + " ("
                + result.Methods.ToString(CultureInfo.InvariantCulture) + " methods, "
                + result.Fields.ToString(CultureInfo.InvariantCulture) + " fields)";
            items.Add(new PackItem(name, line));
        }

        PackItem? more = null;
        if (report.Trimmed > 0)
        {
            more = new PackItem(
                "lcom4/more",
                "- lcom4: " + report.Trimmed.ToString(CultureInfo.InvariantCulture) + " more types over 1 not listed");
        }

        return (items, more);
    }

    private static HashSet<string> BuildAllowedProjectPaths(IReadOnlySet<string> touchedProjects, LoadedSolution loaded)
    {
        HashSet<string> allowed = [with(_ordinal)];
        foreach (LoadedProject project in loaded.Projects)
        {
            if (touchedProjects.Contains(project.AssemblyName))
            {
                _ = allowed.Add(ProcessHelpers.NormalizeFullPath(project.FilePath));
            }
        }

        return allowed;
    }

    private static string FormatDouble(double? value)
        => value?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-";
}
