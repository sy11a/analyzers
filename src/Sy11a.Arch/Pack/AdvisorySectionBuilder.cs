using System.Globalization;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 3 of the review pack, "Advisory" (case 0005 P4, R-004): the
// Type 3 clones touching changed lines and the structural candidates
// the same D21 walk `check --affected` runs (the `ChangedLines`
// overload `StructuralCandidates.Compute` exposes). The pack's P3 reuse
// section is built from the touched types; the advisory section is
// built from the changed files of the diff, so the two never share an
// item.
//
// Order: clones first (by item name ordinally), then candidates (by
// score descending, then by item name ordinally), then unmarked
// shapes (case 0005 step 4 D3): every public named type (class,
// struct, record; not interface, enum, delegate, static class) in a
// touched document whose namespace matches a layer with `shapes:` and
// that `ShapeMarkers.IsMarked` does not flag. The three sub-sections
// are merged into one `PackSection` with names that distinguish them
// (`CloneName`, `CandidateName`, and the shape item names). Only
// `CloneName` and `CandidateName` are reused by
// `CatalogSuggestionsSectionBuilder` as the `<target>` it embeds in
// its own `catalog/<entry>/<smell>/<target>` name; the shape item
// names are advisory-only.
//
// When every list is empty the section carries the single item
// `- no advisory findings`, named `no-advisory-findings`; the
// `PackRenderer` emits the heading only when at least one item is
// kept, so this case still renders the line as the section's only
// content. The clone line format is the brief's:
// `- clone <a path>:<start>-<end> ~ <b path>:<start>-<end>`. The
// candidate line is the one `ReuseSectionBuilder` already prints, so
// the worker's "Reuse" section and the reviewer's "Advisory" section
// use the same wording for their candidate items.
internal static class AdvisorySectionBuilder
{
    private const string NoFindingsName = "no-advisory-findings";

    private const string NoFindingsLine = "- no advisory findings";

    public static PackSection Build(
        IReadOnlyList<CloneRow> clones,
        IReadOnlyList<StructuralCandidate> candidates,
        IReadOnlyList<PackItem> unmarkedShapes)
    {
        ArgumentNullException.ThrowIfNull(clones);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(unmarkedShapes);

        if (clones.Count is 0 && candidates.Count is 0 && unmarkedShapes.Count is 0)
        {
            return new PackSection("Advisory", [new PackItem(NoFindingsName, NoFindingsLine)]);
        }

        List<PackItem> cloneItems = BuildCloneItems(clones);
        List<PackItem> candidateItems = ReuseSectionBuilder.BuildSortedItems(candidates);

        List<PackItem> items = [.. cloneItems, .. candidateItems, .. unmarkedShapes];
        return new PackSection("Advisory", items);
    }

    // The `clone/...` name of a `CloneRow`: `clone/<a path>:<a start>/<b path>:<b start>`.
    // Both the advisory item's own name and the `<target>` the catalog
    // suggestions section embeds go through this single helper, so two
    // sections stay in sync without copying. Path components are
    // repo-relative (`/`-separated) and 1-based line numbers, the same
    // form `CloneRow` carries.
    internal static string CloneName(CloneRow clone)
    {
        string firstStartText = clone.FirstStart.ToString(CultureInfo.InvariantCulture);
        string secondStartText = clone.SecondStart.ToString(CultureInfo.InvariantCulture);
        return "clone/" + clone.FirstRelative + ":" + firstStartText
            + "/" + clone.SecondRelative + ":" + secondStartText;
    }

    // One clone item per `CloneRow`. The line is
    // `- clone <a path>:<start>-<end> ~ <b path>:<start>-<end>`. Sorted
    // ordinally by name so two runs give the same order.
    private static List<PackItem> BuildCloneItems(IReadOnlyList<CloneRow> clones)
    {
        List<PackItem> items = [with(clones.Count)];
        foreach (CloneRow clone in clones)
        {
            string firstStartText = clone.FirstStart.ToString(CultureInfo.InvariantCulture);
            string firstEndText = clone.FirstEnd.ToString(CultureInfo.InvariantCulture);
            string secondStartText = clone.SecondStart.ToString(CultureInfo.InvariantCulture);
            string secondEndText = clone.SecondEnd.ToString(CultureInfo.InvariantCulture);
            string a = clone.FirstRelative + ":" + firstStartText + "-" + firstEndText;
            string b = clone.SecondRelative + ":" + secondStartText + "-" + secondEndText;
            string name = CloneName(clone);
            string line = "- clone " + a + " ~ " + b;
            items.Add(new PackItem(name, line));
        }

        PackItems.SortByName(items);
        return items;
    }
}