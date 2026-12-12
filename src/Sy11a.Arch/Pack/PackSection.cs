namespace Sy11a.Arch.Pack;

// One section of the pack: a title rendered as `## <title>` (when at least
// one item is kept) and the items in priority order, first cut wins
// (case 0005 R-002).
internal sealed record PackSection(string Title, IReadOnlyList<PackItem> Items);
