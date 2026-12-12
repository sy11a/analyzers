using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 2 of the pack, "Debt" (case 0005 R-002 item 2):
//   - one item per manifest `debt: true` rule whose `from` matches a
//     touched layer or module. Matched through the same
//     `RuleEngine.ApplicableRules(namespace)` path section 1 uses, so
//     the two sections cannot diverge; rendered with the shared
//     `RuleItemRenderer` so the line shape is the same;
//   - one item per `metric_debt` entry whose `symbol` is a touched
//     symbol and whose `project` is one of the touched file's
//     projects (a path's `ProjectNames` set, R-012).
// The two groups appear in fixed order: rule debt first, metric debt
// second. Rule debt keeps the order `RuleNumberer.SortAndNumber` gives
// (sorting by name here would re-sort `#10` before `#2`, breaking the
// numbering); metric debt is sorted by name (ordinal). The names are
// stable across runs because they are derived from the manifest and the
// touched set only.
//
// In profile mode (case 0006, R-061), the per-symbol `metric_debt`
// entries are not used; only the rule-level `debt: true` items appear.
// `profileMode: false` keeps the section byte-identical to today.
internal static class DebtSectionBuilder
{
    public static PackSection Build(
        TouchedSet touched,
        ArchitectureManifest manifest,
        RuleEngine engine,
        bool profileMode)
    {
        ArgumentNullException.ThrowIfNull(touched);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(engine);

        List<PackItem> ruleDebt = CollectRuleDebt(touched, manifest, engine);
        List<PackItem> items = ruleDebt;
        if (!profileMode)
        {
            List<PackItem> metricDebt = CollectMetricDebt(touched, manifest);
            metricDebt.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            items = [.. ruleDebt, .. metricDebt];
        }

        return new PackSection("Debt", items);
    }

    private static List<PackItem> CollectRuleDebt(
        TouchedSet touched,
        ArchitectureManifest manifest,
        RuleEngine engine)
    {
        DiagramModel model = DiagramModel.Build(manifest);
        HashSet<string> touchedUnits = model.TouchedUnitsFor(touched.AllNamespaces);

        // The same applicable-rules path section 1 collects through
        // (`RulesSectionBuilder.CollectApplicableRules`), filtered to
        // the debt rules whose `from` is a touched unit.
        List<ManifestRule> collected = [];
        foreach (ManifestRule rule in RulesSectionBuilder.CollectApplicableRules(touched, engine))
        {
            if (!rule.Debt || (rule.From is not "*" && !touchedUnits.Contains(rule.From)))
            {
                continue;
            }

            collected.Add(rule);
        }

        List<PackItem> items = [with(collected.Count)];
        foreach (RuleNumberer.NamedRule named in RuleNumberer.SortAndNumber(collected))
        {
            items.Add(new PackItem("rule/" + named.Name, RuleItemRenderer.Render(named.Rule)));
        }

        return items;
    }

    private static List<PackItem> CollectMetricDebt(TouchedSet touched, ArchitectureManifest manifest)
    {
        Dictionary<string, HashSet<string>> symbolsToProjects = BuildSymbolsToProjects(touched);

        List<MetricDebtEntry> sorted = [.. manifest.MetricDebt];
        sorted.Sort(static (a, b) =>
        {
            int projectCmp = string.CompareOrdinal(a.Project, b.Project);
            return projectCmp is not 0 ? projectCmp : string.CompareOrdinal(a.Symbol, b.Symbol);
        });

        List<PackItem> items = [];
        foreach (MetricDebtEntry entry in sorted)
        {
            if (!symbolsToProjects.TryGetValue(entry.Symbol, out HashSet<string>? projects)
                || !projects.Contains(entry.Project))
            {
                continue;
            }

            string line = "- " + entry.Symbol + " (" + entry.Project + "): " + RenderMetrics(entry);
            items.Add(new PackItem("metric/" + entry.Project + "/" + entry.Symbol, line));
        }

        return items;
    }

    private static Dictionary<string, HashSet<string>> BuildSymbolsToProjects(TouchedSet touched)
    {
        Dictionary<string, HashSet<string>> result = [with(StringComparer.Ordinal)];
        foreach (TouchedFile file in touched.Files)
        {
            foreach (string id in file.SymbolIds)
            {
                if (!result.TryGetValue(id, out HashSet<string>? projects))
                {
                    projects = [with(StringComparer.Ordinal)];
                    result[id] = projects;
                }

                foreach (string project in file.ProjectNames)
                {
                    _ = projects.Add(project);
                }
            }
        }

        return result;
    }

    private static string RenderMetrics(MetricDebtEntry entry)
    {
        List<string> parts = [];
        if (entry.CyclomaticComplexity is int cc)
        {
            parts.Add("cc=" + cc.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (entry.MaintainabilityIndex is int mi)
        {
            parts.Add("mi=" + mi.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (entry.ClassCoupling is int ca)
        {
            parts.Add("ca=" + ca.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (entry.DepthOfInheritance is int doi)
        {
            parts.Add("doi=" + doi.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return string.Join(' ', parts);
    }
}
