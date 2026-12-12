using System.Globalization;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 3 of the pack, "Reuse" (case 0005 R-002 item 3): the structural
// candidates for the touched types, computed through the same D21 walk
// `check --affected` runs (`StructuralCandidates`, the root-id overload
// `ComputeForRootTypeIds` exposes for the pack; the `ChangedLines` overload
// keeps the gate's behaviour unchanged). The semantic candidates are out
// until P5 (#325): the pack header records `semantic: not built` (P1 already).
//
// The root set is whatever root type ids the caller passes (the pack's
// `TouchedSet.TouchedSymbolIds` filtered to `T:` ids; the `similar`
// command passes the resolved symbol's containing type's doc id). A
// namespace-only argument has no touched symbols, so the section is empty
// and its heading is suppressed by `PackRenderer`.
//
// Items are sorted by score descending, then by item name ordinally
// (`reuse/<root id>/<other id>`; the score's leading position keeps the
// high-similarity matches first; the ordinal tie keeps the cut list
// stable across runs). `check --affected`'s advisory output keeps its
// own order (score desc, then paths), so these are two outputs with two
// documented orders. The line formats the score with three decimals in
// invariant culture.
internal static class ReuseSectionBuilder
{
    public static PackSection Build(
        IReadOnlyList<string> rootTypeIds,
        LoadedSolution loaded,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rootTypeIds);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        if (rootTypeIds.Count is 0)
        {
            return new PackSection("Reuse", []);
        }

        IReadOnlyList<StructuralCandidate> candidates = StructuralCandidates.ComputeForRootTypeIds(
            loaded,
            rootTypeIds,
            repositoryRoot,
            cancellationToken);

        List<PackItem> items = BuildSortedItems(candidates);

        return new PackSection("Reuse", items);
    }

    // The `reuse/...` name of a `StructuralCandidate`: `reuse/<root id>/<other id>`.
    // Both the advisory item's own name and the `<target>` the catalog
    // suggestions section embeds go through this single helper, so two
    // sections stay in sync without copying.
    internal static string CandidateName(StructuralCandidate candidate)
        => "reuse/" + candidate.RootTypeId + "/" + candidate.OtherTypeId;

    // The candidate -> sorted `PackItem` shape the pack's "Reuse" and the
    // reviewer's "Advisory" section both consume (case 0005 R-002 item 3
    // and P4 R-004): one `PackItem` per `StructuralCandidate`, named
    // `reuse/<root id>/<other id>`, rendered with `RenderItem`, and sorted
    // score descending, then name ordinally. `internal` so
    // `AdvisorySectionBuilder` shares the same path without duplicating
    // the score format or the sort.
    internal static List<PackItem> BuildSortedItems(IReadOnlyList<StructuralCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        List<(PackItem Item, double Score, string Name)> ordered = [with(candidates.Count)];
        foreach (StructuralCandidate candidate in candidates)
        {
            string name = CandidateName(candidate);
            ordered.Add((new PackItem(name, RenderItem(candidate)), candidate.Score, name));
        }

        ordered.Sort(static (a, b) =>
        {
            int scoreCmp = b.Score.CompareTo(a.Score);
            return scoreCmp is not 0 ? scoreCmp : string.CompareOrdinal(a.Name, b.Name);
        });

        List<PackItem> items = [with(ordered.Count)];
        foreach ((PackItem item, _, _) in ordered)
        {
            items.Add(item);
        }

        return items;
    }

    // The single-line form of a `StructuralCandidate` (case 0005 R-002
    // item 3): the wording every section that shows structural
    // candidates uses (the worker's "Reuse" section in P3, the
    // reviewer's "Advisory" section in P4).
    private static string RenderItem(StructuralCandidate candidate)
    {
        string score = candidate.Score.ToString("0.000", CultureInfo.InvariantCulture);
        return "- " + candidate.RootDisplay + " ~ " + candidate.OtherDisplay
            + " (" + candidate.OtherRelative + "): " + score;
    }
}