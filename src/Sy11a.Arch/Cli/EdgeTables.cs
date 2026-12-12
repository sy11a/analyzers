using System.Globalization;
using System.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

internal sealed class EdgeTables
{
    public List<RuleEdgeRecord> RuleEdges { get; }

    public List<ForbiddenEdgeRecord> ForbiddenEdges { get; }

    public Dictionary<string, string> ModuleNodeIds { get; }

    public Dictionary<string, string> LayerNodeIds { get; }

    private EdgeTables(
        List<RuleEdgeRecord> ruleEdges,
        List<ForbiddenEdgeRecord> forbiddenEdges,
        Dictionary<string, string> moduleNodeIds,
        Dictionary<string, string> layerNodeIds)
    {
        RuleEdges = ruleEdges;
        ForbiddenEdges = forbiddenEdges;
        ModuleNodeIds = moduleNodeIds;
        LayerNodeIds = layerNodeIds;
    }

    // `uses` is the cross-namespace `Use`s recorded by `UseCollector`. The
    // diagram needs the real `Used` (with documentation id and containing
    // type ids) to ask the engine, so the edge list alone is not enough.
    // `focusedModuleName` is non-null for `--module <name>`: in the module
    // diagram the layers of a module collapse into the module's node, in the
    // per-module view they are their own nodes and the other modules' layers
    // collapse into those modules.
    public static EdgeTables Build(
        ArchitectureManifest manifest,
        IReadOnlyList<Use> uses,
        DiagramModel model,
        string? focusedModuleName)
    {
        Dictionary<string, string> moduleNodeIds = BuildNodeIds(manifest.Modules.Select(static m => m.Name), "m_");
        Dictionary<string, string> layerNodeIds = BuildNodeIds(manifest.Layers.Select(static l => l.Name), "l_");

        List<RuleEdgeRecord> ruleEdges = CollectRuleEdges(manifest, model, moduleNodeIds, layerNodeIds, focusedModuleName);
        List<ForbiddenEdgeRecord> forbiddenEdges = CollectForbiddenEdges(uses, manifest, model, moduleNodeIds, layerNodeIds, focusedModuleName);

        return new EdgeTables(ruleEdges, forbiddenEdges, moduleNodeIds, layerNodeIds);
    }

    // Module-diagram rule edges (case 0005 R-002 item 1 "diagram"), one
    // per rule endpoint pair, at layer-or-module granularity (the unit
    // name `ResolveRuleUnitName` returns). The pack filters by touched
    // unit names; the renderer applies `CollapseToModuleDiagram` for
    // display. Sorted ordinally by (from, to, debt) after deduplication.
    public static IReadOnlyList<RuleEdgeTriple> CollectRuleEdgesForDiagram(
        ArchitectureManifest manifest,
        DiagramModel model)
    {
        List<(string From, string To, bool Debt)> tuples = CollectRuleEdgesCore(
            manifest,
            name => ResolveRuleUnitName(name, model));

        return tuples.ConvertAll(static tuple => new RuleEdgeTriple(tuple.From, tuple.To, tuple.Debt));
    }

    private static List<RuleEdgeRecord> CollectRuleEdges(
        ArchitectureManifest manifest,
        DiagramModel model,
        Dictionary<string, string> moduleNodeIds,
        Dictionary<string, string> layerNodeIds,
        string? focusedModuleName)
    {
        List<(string From, string To, bool Debt)> tuples = CollectRuleEdgesCore(
            manifest,
            name => ResolveRuleUnitId(name, model, moduleNodeIds, layerNodeIds, focusedModuleName));

        return tuples.ConvertAll(static tuple => new RuleEdgeRecord(tuple.From, tuple.To, tuple.Debt));
    }

    // Shared inner loop for the rule-edge collectors (one for the
    // Mermaid diagram, one for the pack's "diagram" item). The only
    // difference between callers is the resolver: one maps each
    // endpoint to a node id (`ResolveRuleUnitId`), the other to a
    // unit name (`ResolveRuleUnitName`). Wildcard `from`, non-layer /
    // non-module targets, endpoints the resolver rejects, and
    // self-edges are all skipped. Edges are deduplicated by value
    // equality on (from, to, debt) before sorting, so two manifest
    // rules that collapse to the same edge produce one record and
    // two owned layers of one module pointing at the same target
    // collapse through `ResolveRuleUnitId` to one diagram record.
    private static List<(string From, string To, bool Debt)> CollectRuleEdgesCore(
        ArchitectureManifest manifest,
        Func<string, string?> resolveUnit)
    {
        HashSet<(string From, string To, bool Debt)> seen = [];
        foreach (ManifestRule rule in manifest.Rules)
        {
            if (rule.From is "*")
            {
                continue;
            }

            string? fromResult = resolveUnit(rule.From);
            if (fromResult is null)
            {
                continue;
            }

            foreach (RuleTarget target in rule.To)
            {
                if (target.Kind is not (RuleTargetKind.Layer or RuleTargetKind.Module))
                {
                    continue;
                }

                string? toResult = resolveUnit(target.Value);
                if (toResult is null)
                {
                    continue;
                }

                if (string.Equals(fromResult, toResult, StringComparison.Ordinal))
                {
                    continue;
                }

                _ = seen.Add((fromResult, toResult, rule.Debt));
            }
        }

        List<(string From, string To, bool Debt)> result = [.. seen];
        result.Sort(static (a, b) =>
        {
            int byFrom = string.CompareOrdinal(a.From, b.From);
            if (byFrom is not 0)
            {
                return byFrom;
            }

            int byTo = string.CompareOrdinal(a.To, b.To);
            if (byTo is not 0)
            {
                return byTo;
            }

            return a.Debt.CompareTo(b.Debt);
        });
        return result;
    }

    // Maps a manifest unit (the `from` or `to` of a rule, or the
    // namespace-resolved unit of a use) to a diagram node id:
    //   - a module name -> the module's node id;
    //   - a layer name -> the layer's id when `focusedModuleName` names the
    //     layer's owning module (the layer IS the node in that subgraph);
    //     otherwise -> the layer's owning module's id (the module diagram, and
    //     a per-module view that asks about another module's layer);
    //   - a free layer (no owning module) -> the layer's own id.
    private static string? ResolveRuleUnitId(
        string name,
        DiagramModel model,
        Dictionary<string, string> moduleNodeIds,
        Dictionary<string, string> layerNodeIds,
        string? focusedModuleName)
    {
        if (moduleNodeIds.TryGetValue(name, out string? mid))
        {
            return mid;
        }

        if (!layerNodeIds.TryGetValue(name, out string? lid))
        {
            return null;
        }

        if (model.LayerOwningModule.TryGetValue(name, out string? owner))
        {
            if (focusedModuleName is not null
                && string.Equals(owner, focusedModuleName, StringComparison.Ordinal))
            {
                return lid;
            }

            return moduleNodeIds.TryGetValue(owner, out string? omid) ? omid : null;
        }

        return lid;
    }

    // Returns the unit name at layer-or-module granularity when `name`
    // is a known module or layer (a module name as-is, a layer name
    // as-is), null otherwise. No collapse: the layer->module collapse
    // for display is `CollapseToModuleDiagram`. The pack's touched
    // units come from `DiagramModel.ResolveLayerOrModule` at the same
    // granularity, so `touchedUnits.Contains(edge.From)` matches
    // precisely: a touched layer only filters its own rules, not
    // every other layer of its owning module.
    private static string? ResolveRuleUnitName(string name, DiagramModel model)
    {
        foreach (ManifestModule module in model.Modules)
        {
            if (string.Equals(module.Name, name, StringComparison.Ordinal))
            {
                return module.Name;
            }
        }

        foreach (ManifestLayer layer in model.Layers)
        {
            if (string.Equals(layer.Name, name, StringComparison.Ordinal))
            {
                return layer.Name;
            }
        }

        return null;
    }

    // The collapse to module-diagram granularity for display (the
    // Mermaid diagram's view): a module name as-is, an owned layer
    // collapses to the owning module's name, a free layer as-is.
    // The single source of truth for "what owns what" is
    // `DiagramModel.LayerOwningModule`. Used by the pack's "diagram"
    // item so the rendered `A -> B` matches the Mermaid granularity.
    internal static string CollapseToModuleDiagram(string name, DiagramModel model)
    {
        if (model.LayerOwningModule.TryGetValue(name, out string? owner))
        {
            return owner;
        }

        return name;
    }

    private static List<ForbiddenEdgeRecord> CollectForbiddenEdges(
        IReadOnlyList<Use> uses,
        ArchitectureManifest manifest,
        DiagramModel model,
        Dictionary<string, string> moduleNodeIds,
        Dictionary<string, string> layerNodeIds,
        string? focusedModuleName)
    {
        // The diagram runs on a separate engine from the rule passes: that
        // way the diagram's `Decide` calls cannot widen the run's SYA1102 / SYA1103 hit
        // sets, and the rule-passes engine stays the single source of truth
        // for the gate's findings. The diagram engine records into its own
        // hit sets, which we never read.
        RuleEngine diagramEngine = new(manifest);

        HashSet<(string From, string To)> seen = [];
        List<ForbiddenEdgeRecord> result = [];
        foreach (Use use in uses)
        {
            string? fromUnit = model.ResolveLayerOrModule(use.SourceNamespace);
            string? toUnit = model.ResolveLayerOrModule(use.Used.TargetNamespace);
            if (fromUnit is null || toUnit is null)
            {
                continue;
            }

            string? fromId = ResolveRuleUnitId(fromUnit, model, moduleNodeIds, layerNodeIds, focusedModuleName);
            string? toId = ResolveRuleUnitId(toUnit, model, moduleNodeIds, layerNodeIds, focusedModuleName);
            if (fromId is null || toId is null)
            {
                continue;
            }

            if (string.Equals(fromId, toId, StringComparison.Ordinal))
            {
                continue;
            }

            // `Use.Used` carries the real documentation id and containing
            // type ids; the diagram engine decides against the same shape
            // the rule passes see, so a use allowed only by a `T:` allow
            // entry or by a deny pattern keyed on a containing type stays
            // allowed (or forbidden) here, not the other way around.
            UseDecision decision = diagramEngine.Decide(use.SourceNamespace, use.Used);
            if (decision.Kind is UseDecisionKind.Allowed)
            {
                continue;
            }

            if (seen.Add((fromId, toId)))
            {
                result.Add(new ForbiddenEdgeRecord(fromId, toId));
            }
        }

        result.Sort(static (a, b) =>
        {
            int byFrom = string.CompareOrdinal(a.FromNodeId, b.FromNodeId);
            if (byFrom is not 0)
            {
                return byFrom;
            }

            return string.CompareOrdinal(a.ToNodeId, b.ToNodeId);
        });
        return result;
    }

    private static Dictionary<string, string> BuildNodeIds(IEnumerable<string> names, string prefix)
    {
        Dictionary<string, string> result = [with(StringComparer.Ordinal)];
        // Tracks how many times we've emitted an id with the bare sanitized
        // form (i.e., without a numeric suffix). The first emission uses the
        // bare form; the second uses `_2`, the third `_3`, etc.
        Dictionary<string, int> count = [with(StringComparer.Ordinal)];
        foreach (string name in names)
        {
            string id = SanitizeId(prefix + name);
            if (count.TryGetValue(id, out int prior))
            {
                int next = prior + 1;
                id = id + "_" + next.ToString(CultureInfo.InvariantCulture);
                count[SanitizeId(prefix + name)] = next;
            }
            else
            {
                count[id] = 1;
            }

            result[name] = id;
        }

        return result;
    }

    private static string SanitizeId(string text)
    {
        StringBuilder sb = new(text.Length);
        foreach (char c in text)
        {
            if (c is (>= 'A' and <= 'Z')
                or (>= 'a' and <= 'z')
                or (>= '0' and <= '9')
                or '_')
            {
                _ = sb.Append(c);
            }
            else
            {
                _ = sb.Append('_');
            }
        }

        if (sb.Length is 0)
        {
            return "node";
        }

        if (sb[0] is >= '0' and <= '9')
        {
            _ = sb.Insert(0, '_');
        }

        return sb.ToString();
    }
}
