namespace Sy11a.Arch.Pack;

// Helpers over the `PackItem` list. `SortByName` is the sort the
// section builders share when an item's order is just its name
// (case 0005 R-002: the cut list and the kept list are stable
// across runs on the same tree).
internal static class PackItems
{
    public static void SortByName(List<PackItem> items)
        => items.Sort(static (x, y) => string.CompareOrdinal(x.Name, y.Name));
}