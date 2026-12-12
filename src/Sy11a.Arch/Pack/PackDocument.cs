namespace Sy11a.Arch.Pack;

// The context pack document model (case 0005 Shape item 3): the header
// line (always written, never counted against the budget) and the
// sections in priority order.
internal sealed record PackDocument(string Header, IReadOnlyList<PackSection> Sections);
