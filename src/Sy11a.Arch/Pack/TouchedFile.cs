namespace Sy11a.Arch.Pack;

// A working file (existing) the pack needs facts about. `NamespacesList`
// / `SymbolIdList` (not `Namespaces` / `SymbolIds`) so the abstract
// `TouchedItem` properties (`override`) line up under their short names
// for the renderer.
//
// `ProjectNames` holds the touched file's `project.AssemblyName`, the
// project identity `MetricDebtBuilder` and the `metric_debt:` block in
// `architecture.yaml` share. A path shared by linked projects (or by
// partial parts in two projects) lists every project's assembly name.
//
// `DeclaredTypeFullNames` is the list of `INamedTypeSymbol.ToDisplayString()`
// for every class, struct, record, enum or interface declared in this
// file (case 0005 P2 Shape item 4): the same shape `Lcom4Calculator`
// reports, so the structure section can match touched types against its
// own report without going back through the Roslyn model.
internal sealed record TouchedFile(
    string RepoRelativePath,
    IReadOnlyList<string> ProjectNames,
    IReadOnlyList<string> NamespacesList,
    IReadOnlyList<string> SymbolIdList,
    IReadOnlyList<string> DeclaredTypeFullNames) : TouchedItem
{
    public override IReadOnlyList<string> Namespaces => NamespacesList;

    public override IReadOnlyList<string> SymbolIds => SymbolIdList;
}
