namespace Sy11a.Arch.Cli;

// One module-diagram rule edge as (from, to, debt) at layer-or-module
// granularity (the unit name `EdgeTables.ResolveRuleUnitName` returns:
// a module name as-is, a layer name as-is; the pack applies the
// layer->module collapse for display via `EdgeTables.CollapseToModuleDiagram`).
// The pack filters by touched unit names (the same granularity
// `DiagramModel.ResolveLayerOrModule` returns); the Mermaid diagram
// goes through `RuleEdgeRecord` / node ids.
internal sealed record RuleEdgeTriple(string From, string To, bool Debt);
