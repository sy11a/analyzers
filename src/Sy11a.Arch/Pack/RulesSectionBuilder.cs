using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 1 of the pack, "Rules" (case 0005 R-002 item 1):
//   - one item per applicable rule: `RuleEngine.ApplicableRules(namespace)`
//     over the touched namespaces, deduplicated, then sorted and named
//     by the shared `RuleNumberer.SortAndNumber` (which sorts by `From`
//     then by the rendered targets through `RuleItemRenderer.RenderTarget`,
//     the same order section 2 ("Debt") numbers with). The one-line
//     render is shared with section 2 through `RuleItemRenderer`;
//   - one item per touched layer's `deny` entry: `deny: <entries>`;
//     the principle is not exposed by `RuleEngine` (the engine keeps
//     deny sources private), so only the entries are listed;
//   - one item "diagram": a compact text form of the manifest rules
//     whose endpoints are both layer or module names, rendered from
//     `EdgeTables.CollectRuleEdgesForDiagram` (the same granularity
//     the module diagram uses). The result is filtered to those
//     whose `from` is one of the touched units, collapsed to
//     module-diagram granularity for display, deduplicated on the
//     collapsed form, and rendered `A -> B` / `A -.-> B` for debt.
internal static class RulesSectionBuilder
{
    private const string DiagramName = "diagram";

    private const string DenyPrefix = "deny:";

    public static PackSection Build(
        TouchedSet touched,
        ArchitectureManifest manifest,
        RuleEngine engine)
    {
        ArgumentNullException.ThrowIfNull(touched);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(engine);

        DiagramModel model = DiagramModel.Build(manifest);
        HashSet<string> touchedLayers = TouchedLayerNames(touched, model);
        HashSet<string> touchedUnits = model.TouchedUnitsFor(touched.AllNamespaces);

        List<PackItem> items = RenderRuleItems(CollectApplicableRules(touched, engine));
        items.AddRange(CollectLayerDenies(touchedLayers, manifest));
        items.Add(BuildDiagramItem(manifest, model, touchedUnits));

        return new PackSection("Rules", items);
    }

    private static HashSet<string> TouchedLayerNames(TouchedSet touched, DiagramModel model)
    {
        HashSet<string> result = [with(StringComparer.Ordinal)];
        foreach (string unit in model.TouchedUnitsFor(touched.AllNamespaces))
        {
            foreach (ManifestLayer layer in model.Layers)
            {
                if (string.Equals(layer.Name, unit, StringComparison.Ordinal))
                {
                    _ = result.Add(layer.Name);
                }
            }
        }

        return result;
    }

    // The applicable rules of the touched namespaces, deduplicated in
    // first-encounter order. Shared with DebtSectionBuilder (section
    // 2): its rule-debt items are a filter of this same collection
    // path, so the two sections cannot diverge.
    internal static List<ManifestRule> CollectApplicableRules(TouchedSet touched, RuleEngine engine)
    {
        HashSet<ManifestRule> seen = [];
        List<ManifestRule> collected = [];
        foreach (string ns in touched.AllNamespaces)
        {
            foreach (ManifestRule rule in engine.ApplicableRules(ns))
            {
                if (seen.Add(rule))
                {
                    collected.Add(rule);
                }
            }
        }

        return collected;
    }

    private static List<PackItem> RenderRuleItems(List<ManifestRule> collected)
    {
        List<PackItem> items = [with(collected.Count)];
        foreach (RuleNumberer.NamedRule named in RuleNumberer.SortAndNumber(collected))
        {
            items.Add(new PackItem(named.Name, RuleItemRenderer.Render(named.Rule)));
        }

        return items;
    }

    private static IEnumerable<PackItem> CollectLayerDenies(
        HashSet<string> touchedLayerNames,
        ArchitectureManifest manifest)
    {
        foreach (ManifestLayer layer in OrdinalSortedLayers(manifest.Layers))
        {
            if (layer.Deny.Length is 0)
            {
                continue;
            }

            if (!touchedLayerNames.Contains(layer.Name))
            {
                continue;
            }

            List<string> entries = [.. layer.Deny];
            entries.Sort(StringComparer.Ordinal);
            yield return new PackItem(
                LayerDenyName(layer.Name),
                "- " + layer.Name + " " + DenyPrefix + " " + string.Join(", ", entries));
        }
    }

    private static PackItem BuildDiagramItem(
        ArchitectureManifest manifest,
        DiagramModel model,
        HashSet<string> touchedUnits)
    {
        if (touchedUnits.Count is 0)
        {
            return new PackItem(DiagramName, "- diagram: (no touched layers)");
        }

        HashSet<string> renderedSeen = [with(global::System.StringComparer.Ordinal)];
        List<string> lines = [];
        foreach (RuleEdgeTriple edge in EdgeTables.CollectRuleEdgesForDiagram(manifest, model))
        {
            if (!touchedUnits.Contains(edge.From))
            {
                continue;
            }

            string fromDisplay = EdgeTables.CollapseToModuleDiagram(edge.From, model);
            string toDisplay = EdgeTables.CollapseToModuleDiagram(edge.To, model);
            if (string.Equals(fromDisplay, toDisplay, StringComparison.Ordinal))
            {
                continue;
            }

            string line = fromDisplay + (edge.Debt ? " -.-> " : " -> ") + toDisplay;
            if (renderedSeen.Add(line))
            {
                lines.Add(line);
            }
        }

        lines.Sort(StringComparer.Ordinal);

        if (lines.Count is 0)
        {
            return new PackItem(DiagramName, "- diagram: (no edges between the touched layers)");
        }

        List<string> rendered = [with(lines.Count)];
        foreach (string line in lines)
        {
            rendered.Add("- diagram: " + line);
        }

        return new PackItem(DiagramName, string.Join('\n', rendered));
    }

    private static string LayerDenyName(string layerName) => layerName + "/deny";

    private static List<ManifestLayer> OrdinalSortedLayers(IReadOnlyList<ManifestLayer> layers)
    {
        List<ManifestLayer> copy = [.. layers];
        copy.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return copy;
    }
}
