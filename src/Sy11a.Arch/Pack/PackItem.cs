namespace Sy11a.Arch.Pack;

// One rendered line or block in a section of the pack, plus the short name
// the Cut list shows when the item is cut from the budget (case 0005 R-002).
internal sealed record PackItem(string Name, string Text);
