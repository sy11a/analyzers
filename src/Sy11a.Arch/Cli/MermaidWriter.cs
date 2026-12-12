using System.Globalization;
using System.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// Writes the Mermaid `flowchart LR` for case 0004 R-055. Stateless; takes the
// pre-built model and edge tables and returns a string. Two views: the full
// module diagram and the subgraph for `--module <name>` (R-057).
//
// `tables.LayerNodeIds` carries every manifest layer's node id, not only
// free layers: the per-module subgraph needs the focused module's own
// layer ids as `insideIds`, and the module diagram's `AppendFreeLayerNodes`
// / `AppendOutsideLayerNodes` filter to free layers by checking
// `model.LayerOwningModule.ContainsKey`, so the wider id map is harmless
// there.
internal static class MermaidWriter
{
    public static string WriteModuleDiagram(DiagramModel model, EdgeTables tables)
    {
        StringBuilder sb = new();
        _ = sb.AppendLine("flowchart LR");

        AppendModuleNodes(sb, model, tables);
        AppendFreeLayerNodes(sb, model, tables);
        int edgeIndex = AppendRuleEdges(sb, tables.RuleEdges);
        AppendForbiddenEdges(sb, tables.ForbiddenEdges, edgeIndex);

        return sb.ToString();
    }

    public static string WriteModuleSubgraph(DiagramModel model, string moduleName, EdgeTables tables)
    {
        IReadOnlyList<string> layers = model.LayersOfModule(moduleName);
        HashSet<string> insideIds = [with(global::System.StringComparer.Ordinal)];
        foreach (string layer in layers)
        {
            if (tables.LayerNodeIds.TryGetValue(layer, out string? id))
            {
                _ = insideIds.Add(id);
            }
        }

        HashSet<string> outsideIds = [with(global::System.StringComparer.Ordinal)];
        foreach (ManifestModule other in model.Modules)
        {
            if (!string.Equals(other.Name, moduleName, StringComparison.Ordinal))
            {
                _ = outsideIds.Add(tables.ModuleNodeIds[other.Name]);
            }
        }

        foreach (ManifestLayer layer in model.Layers)
        {
            if (!model.LayerOwningModule.ContainsKey(layer.Name))
            {
                _ = outsideIds.Add(tables.LayerNodeIds[layer.Name]);
            }
        }

        StringBuilder sb = new();
        _ = sb.AppendLine("flowchart LR");

        AppendSubgraphHeader(sb, model, moduleName, layers, tables);
        AppendOutsideModuleNodes(sb, model, moduleName, tables);
        AppendOutsideLayerNodes(sb, model, tables);
        int edgeIndex = AppendFilteredRuleEdges(sb, tables.RuleEdges, insideIds, outsideIds);
        AppendFilteredForbiddenEdges(sb, tables.ForbiddenEdges, insideIds, outsideIds, edgeIndex);

        return sb.ToString();
    }

    private static void AppendModuleNodes(StringBuilder sb, DiagramModel model, EdgeTables tables)
    {
        foreach (ManifestModule module in model.Modules)
        {
            _ = sb.Append(' ');
            _ = sb.Append(tables.ModuleNodeIds[module.Name]);
            _ = sb.Append('[');
            _ = sb.Append(EscapeLabel(module.Name));
            _ = sb.AppendLine("]");
        }
    }

    private static void AppendFreeLayerNodes(StringBuilder sb, DiagramModel model, EdgeTables tables)
    {
        foreach (ManifestLayer layer in model.Layers)
        {
            if (model.LayerOwningModule.ContainsKey(layer.Name))
            {
                continue;
            }

            _ = sb.Append(' ');
            _ = sb.Append(tables.LayerNodeIds[layer.Name]);
            _ = sb.Append('[');
            _ = sb.Append(EscapeLabel(layer.Name));
            _ = sb.AppendLine("]");
        }
    }

    private static int AppendRuleEdges(StringBuilder sb, IReadOnlyList<RuleEdgeRecord> edges)
    {
        int edgeIndex = 0;
        foreach (RuleEdgeRecord edge in edges)
        {
            AppendRuleEdge(sb, edge);
            edgeIndex++;
        }

        return edgeIndex;
    }

    private static void AppendRuleEdge(StringBuilder sb, RuleEdgeRecord edge)
    {
        _ = sb.Append(' ');
        _ = sb.Append(edge.FromNodeId);
        _ = sb.Append(edge.Debt ? " -.->|debt| " : " --> ");
        _ = sb.AppendLine(edge.ToNodeId);
    }

    private static void AppendForbiddenEdges(StringBuilder sb, IReadOnlyList<ForbiddenEdgeRecord> forbiddenEdges, int edgeIndex)
    {
        foreach (ForbiddenEdgeRecord edge in forbiddenEdges)
        {
            AppendForbiddenEdge(sb, edge, edgeIndex);
            edgeIndex++;
        }
    }

    private static void AppendForbiddenEdge(StringBuilder sb, ForbiddenEdgeRecord edge, int edgeIndex)
    {
        _ = sb.Append(' ');
        _ = sb.Append(edge.FromNodeId);
        _ = sb.Append(" -->|forbidden| ");
        _ = sb.AppendLine(edge.ToNodeId);
        _ = sb.Append(" linkStyle ");
        _ = sb.Append(edgeIndex.ToString(CultureInfo.InvariantCulture));
        _ = sb.AppendLine(" stroke:red");
    }

    private static void AppendSubgraphHeader(
        StringBuilder sb,
        DiagramModel model,
        string moduleName,
        IReadOnlyList<string> layers,
        EdgeTables tables)
    {
        ManifestModule? target = model.Modules.FirstOrDefault(m => string.Equals(m.Name, moduleName, StringComparison.Ordinal));
        if (target is null)
        {
            return;
        }

        _ = sb.Append(" subgraph ");
        _ = sb.AppendLine(EscapeLabel(target.Name));
        foreach (string layer in layers)
        {
            if (!tables.LayerNodeIds.TryGetValue(layer, out string? id))
            {
                continue;
            }

            _ = sb.Append("  ");
            _ = sb.Append(id);
            _ = sb.Append('[');
            _ = sb.Append(EscapeLabel(layer));
            _ = sb.AppendLine("]");
        }

        _ = sb.AppendLine(" end");
    }

    private static void AppendOutsideModuleNodes(StringBuilder sb, DiagramModel model, string moduleName, EdgeTables tables)
    {
        foreach (ManifestModule other in model.Modules)
        {
            if (string.Equals(other.Name, moduleName, StringComparison.Ordinal))
            {
                continue;
            }

            _ = sb.Append(' ');
            _ = sb.Append(tables.ModuleNodeIds[other.Name]);
            _ = sb.Append('[');
            _ = sb.Append(EscapeLabel(other.Name));
            _ = sb.AppendLine("]");
        }
    }

    private static void AppendOutsideLayerNodes(StringBuilder sb, DiagramModel model, EdgeTables tables)
    {
        foreach (ManifestLayer layer in model.Layers)
        {
            if (model.LayerOwningModule.ContainsKey(layer.Name))
            {
                continue;
            }

            _ = sb.Append(' ');
            _ = sb.Append(tables.LayerNodeIds[layer.Name]);
            _ = sb.Append('[');
            _ = sb.Append(EscapeLabel(layer.Name));
            _ = sb.AppendLine("]");
        }
    }

    private static int AppendFilteredRuleEdges(
        StringBuilder sb,
        IReadOnlyList<RuleEdgeRecord> edges,
        HashSet<string> insideIds,
        HashSet<string> outsideIds)
    {
        int edgeIndex = 0;
        foreach (RuleEdgeRecord edge in edges)
        {
            if (!IsInsideOrOutside(edge.FromNodeId, insideIds, outsideIds)
                || !IsInsideOrOutside(edge.ToNodeId, insideIds, outsideIds))
            {
                continue;
            }

            AppendRuleEdge(sb, edge);
            edgeIndex++;
        }

        return edgeIndex;
    }

    private static void AppendFilteredForbiddenEdges(
        StringBuilder sb,
        IReadOnlyList<ForbiddenEdgeRecord> edges,
        HashSet<string> insideIds,
        HashSet<string> outsideIds,
        int edgeIndex)
    {
        foreach (ForbiddenEdgeRecord edge in edges)
        {
            if (!IsInsideOrOutside(edge.FromNodeId, insideIds, outsideIds)
                || !IsInsideOrOutside(edge.ToNodeId, insideIds, outsideIds))
            {
                continue;
            }

            AppendForbiddenEdge(sb, edge, edgeIndex);
            edgeIndex++;
        }
    }

    private static bool IsInsideOrOutside(string id, HashSet<string> inside, HashSet<string> outside)
        => inside.Contains(id) || outside.Contains(id);

    // The ShownText cleaning is defence in depth: today no name can reach it unclean, because
    // ManifestReader rejects module and layer names that do not match [A-Za-z][A-Za-z0-9_-]*.
    // Keep it for the day that rule loosens (#763).
    private static string EscapeLabel(string value)
    {
        StringBuilder sb = new(value.Length + 2);
        _ = sb.Append('"');
        foreach (char c in ShownText.Clean(value.Replace('\r', ' ').Replace('\n', ' ')))
        {
            if (c is '"' or '\\')
            {
                _ = sb.Append('\\');
            }

            if (c is '\n' or '\r')
            {
                _ = sb.Append(' ');
                continue;
            }

            _ = sb.Append(c);
        }

        _ = sb.Append('"');
        return sb.ToString();
    }
}
