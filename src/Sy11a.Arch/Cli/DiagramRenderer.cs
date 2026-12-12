using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// Mermaid `flowchart LR` rendering for case 0004 R-055 and R-057.
//
// Two views:
//   - The module diagram (no `--module`): nodes = manifest modules, plus
//     each layer that belongs to no module as its own node. An edge A -> B
//     when some rule from a layer/module of A allows a layer/module of B.
//     Edges from `debt` rules are dotted with the label `debt`
//     (`A -.->|debt| B`). Forbidden edges: observed uses between the two
//     units that the rules do not allow (`RuleEngine.Decide` not Allowed),
//     drawn `A -->|forbidden| B` and coloured red with `linkStyle`.
//     Self-edges are omitted.
//   - The per-module view (`--module <name>`): a `subgraph` for that module
//     with its layers as nodes, and its edges to other modules or free
//     layers as above, at layer granularity inside the module. An unknown
//     name: exit 2 with the known names.
//
// Sets, packaged sets (`@...`) and `N:`/`T:` targets are not drawn.
//
// Node ids are sanitized to `[A-Za-z0-9_]` with a numeric suffix on
// collision; labels are the names, quoted. Output is ordinal-sorted so
// it is deterministic. The output prints a Mermaid `flowchart LR` to
// stdout; no file is written (R-057).
internal static class DiagramRenderer
{
    internal sealed record Result(string Mermaid, IReadOnlyList<string> KnownModules, bool ModuleExists);

    public static Result RenderModuleDiagram(
        ArchitectureManifest manifest,
        IReadOnlyList<Use> uses)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        DiagramModel model = DiagramModel.Build(manifest);
        EdgeTables tables = EdgeTables.Build(manifest, uses, model, focusedModuleName: null);
        string mermaid = MermaidWriter.WriteModuleDiagram(model, tables);
        return new Result(mermaid, model.Modules.Select(static m => m.Name).ToList(), ModuleExists: true);
    }

    public static Result RenderModuleSubgraph(
        ArchitectureManifest manifest,
        string moduleName,
        IReadOnlyList<Use> uses)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        DiagramModel model = DiagramModel.Build(manifest);
        bool moduleExists = model.Modules.Any(m => string.Equals(m.Name, moduleName, StringComparison.Ordinal));
        EdgeTables tables = EdgeTables.Build(manifest, uses, model, focusedModuleName: moduleName);
        string mermaid = MermaidWriter.WriteModuleSubgraph(model, moduleName, tables);
        return new Result(mermaid, model.Modules.Select(static m => m.Name).ToList(), moduleExists);
    }
}
