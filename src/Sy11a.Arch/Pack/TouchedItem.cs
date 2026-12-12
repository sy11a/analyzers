namespace Sy11a.Arch.Pack;

// One touched item (case 0005 P1): a working file (existing) or a target
// namespace (a file that does not exist yet, S-1).
internal abstract record TouchedItem
{
    // The namespaces declared in the file or named on the command line.
    // Sorted ordinally. Empty (a file with top-level types outside any
    // namespace) is allowed: its `""` entry means "global namespace".
    public abstract IReadOnlyList<string> Namespaces { get; }

    // The touched types and members declared in the file; documentation
    // ids. Empty for a namespace-only argument.
    public abstract IReadOnlyList<string> SymbolIds { get; }
}
