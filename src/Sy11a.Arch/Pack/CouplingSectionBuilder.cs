using System.Globalization;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// Section 5 of the pack, "Change coupling" (case 0005 R-002 item 5,
// 0004 R-050):
//   - reuse `CheckCouplingLog.FetchAsync`, `ChangeCouplingInput.Build`
//     and `ChangeCouplingCalculator.Compute` over the loaded solution,
//     the same code path `check` uses;
//   - keep only the pairs whose `PathA` or `PathB` is a touched file
//     (repo-relative, `/`); a touched namespace without a file has
//     nothing to key the coupling on, so this section is empty for it.
//   - render one line per kept pair with the fields the report has
//     (`PathA`, `PathB`, degree, shared) read from
//     `CouplingReport.Pairs`. The touched side is shown first; when
//     both sides are touched, the names stay in ordinal order.
//
// When git is unavailable, the section renders a single
// `- change coupling: git unavailable` line under the heading, the
// shape `ArchReportSections.AppendChangeCoupling` uses for the `check`
// report (case 0004 R-050). Empty else: a namespace-only argument
// yields no pairs because no file is touched, and the heading is
// suppressed (`PackRenderer` skips sections whose `KeptCount` is 0).
internal static class CouplingSectionBuilder
{
    // The caller (PackOutput) holds the guards and the empty-touched
    // case; this method builds the section for the touched files.
    internal static async Task<PackSection> BuildForTouchedFilesAsync(
        HashSet<string> touchedFiles,
        LoadedSolution loaded,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        string couplingLog = await CheckCouplingLog.FetchAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        ChangeCouplingInput input = ChangeCouplingInput.Build(loaded, repositoryRoot);
        CouplingReport report = ChangeCouplingCalculator.Compute(couplingLog, input.Entities, touchedFiles);

        List<PackItem> items = [];
        if (report.GitUnavailable)
        {
            items.Add(new PackItem("git-unavailable", "- change coupling: git unavailable"));
            return new PackSection("Change coupling", items);
        }

        List<Pair> ordered = [.. report.Pairs];
        ordered.Sort(static (a, b) =>
        {
            int aLeft = string.CompareOrdinal(a.PathA, b.PathA);
            return aLeft is not 0 ? aLeft : string.CompareOrdinal(a.PathB, b.PathB);
        });
        foreach (Pair pair in ordered)
        {
            items.Add(BuildItem(pair, touchedFiles));
        }

        return new PackSection("Change coupling", items);
    }

    internal static HashSet<string> BuildTouchedFiles(TouchedSet touched)
    {
        HashSet<string> set = [with(StringComparer.Ordinal)];
        foreach (TouchedFile file in touched.Files)
        {
            _ = set.Add(file.RepoRelativePath);
        }

        return set;
    }

    private static PackItem BuildItem(Pair pair, HashSet<string> touchedFiles)
    {
        // Put the touched side first; if both sides are touched, keep
        // the ordinal order (less-than-sound), same shape as the
        // `coupling/<less>/<greater>` name. The name stays the
        // canonical less/greater pair so it does not flip when only one
        // side is touched.
        bool aTouched = touchedFiles.Contains(pair.PathA);
        bool bTouched = touchedFiles.Contains(pair.PathB);
        bool swap = !aTouched && bTouched;
        string left = swap ? pair.PathB : pair.PathA;
        string right = swap ? pair.PathA : pair.PathB;

        string line = "- " + left + " <-> " + right + ": "
            + pair.Degree.ToString(CultureInfo.InvariantCulture) + "% over "
            + pair.Shared.ToString(CultureInfo.InvariantCulture) + " shared revisions";
        string name = "coupling/" + OrdinalLess(pair.PathA, pair.PathB) + "/" + OrdinalGreater(pair.PathA, pair.PathB);
        return new PackItem(name, line);
    }

    // Names are paired: smaller path first, larger second. The order is
    // fixed to keep the `coupling/A/B` name stable across runs even when
    // the rendering line swaps the touched side to the front.
    private static string OrdinalLess(string a, string b)
        => string.CompareOrdinal(a, b) <= 0 ? a : b;

    private static string OrdinalGreater(string a, string b)
        => string.CompareOrdinal(a, b) > 0 ? a : b;
}
