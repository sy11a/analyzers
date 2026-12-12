namespace Sy11a.Arch.Pack;

// A target namespace: an existing or planned namespace the pack wants
// rules and debt for. A file that does not exist yet (S-1) gives just
// the namespace; the touched symbols come from the loaded solution at a
// later slice.
internal sealed record TouchedNamespace(string Namespace) : TouchedItem
{
    public override IReadOnlyList<string> Namespaces { get; } = [Namespace];

    public override IReadOnlyList<string> SymbolIds { get; } = [];
}
