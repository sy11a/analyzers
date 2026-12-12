using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// The verdict pass over the arch profile report (case 0006 R-080 to
// R-082). Arch already loaded its head compilations through
// MSBuildWorkspace for the walk, so `VerdictCompilations` is built once
// via `VerdictCompilations.FromCompilations` (case 0006 step 7 T4) on
// the head's `LoadedProject` list, with each project's TFM extracted
// from the `(tfm)` suffix MSBuildWorkspace puts on `Project.Name` for
// multi-targeted projects (a single-target project's name has no
// suffix, so the TFM is the empty string). The verdict-check results are
// produced once for the owned IDs (`ProfileRuleOwnership.IsArchOwned`,
// scoped to the arch-owned list so a lint-owned verdict entry never
// trips over an arch finding).
//
// `RunIfNeeded` is the single entry the profile check calls: it builds
// the verdict pass only when at least one failing finding could be
// covered (an arch-owned verdict entry, or a block-effect failing finding
// in a `.cs` file (its symbol and body hash go into the report, R-082));
// the decision follows the effect split (#512 item 5). A run with
// no verdict pass returns null and `ArchProfileReportBuilder` produces
// today's report unchanged.
internal sealed record ArchProfileVerdictPass(
    VerdictCompilations Compilations,
    IReadOnlyList<VerdictCheckResult> Results)
{
    // Decide whether the verdict pass is worth running at all, build the
    // `VerdictCompilations` from the loaded projects, and run the
    // arch-owned verdict checks. Returns null when the pass is not
    // needed (no arch-owned verdict, no block-effect failing `.cs` finding), so the
    // caller can write the no-verdict report byte-identically to today.
    //
    // `compilations` is the list of head compilations the loader already
    // produced through MSBuildWorkspace, in `ready.Loaded.Projects`
    // order; the same order is preserved here so `ProjectsOf` / `KeyAt`
    // lookups resolve deterministically. `repositoryRoot` is the
    // repository root gate.json names (`settings.Repository`), used to
    // normalise every per-finding path the report carries.
    public static ArchProfileVerdictPass? RunIfNeeded(
        IReadOnlyList<VerdictEntry> verdictEntries,
        IReadOnlyList<LoadedProject> compilations,
        string repositoryRoot,
        IReadOnlyList<ProfileFinding> blockingFindings)
    {
        ArgumentNullException.ThrowIfNull(verdictEntries);
        ArgumentNullException.ThrowIfNull(compilations);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(blockingFindings);

        bool needsVerdictPass = AnyArchOwnedVerdict(verdictEntries) || AnyCsFinding(blockingFindings);
        if (!needsVerdictPass)
        {
            return null;
        }

        List<VerdictProjectCompilation> verdictProjects = [];
        foreach (LoadedProject loaded in compilations)
        {
            verdictProjects.Add(new VerdictProjectCompilation(
                Path.GetFileNameWithoutExtension(loaded.FilePath),
                ExtractTargetFramework(loaded.Name),
                loaded.Compilation));
        }

        VerdictCompilations verdictCompilations = VerdictCompilations.FromCompilations(verdictProjects, repositoryRoot);

        IReadOnlyList<VerdictCheckResult> results = verdictCompilations.CheckAll(
            verdictEntries,
            owns: static id => ProfileRuleOwnership.IsArchOwned(id));

        return new ArchProfileVerdictPass(verdictCompilations, results);
    }

    // `MSBuildWorkspace.Project.Name` for a multi-targeted project is
    // `Foo(net8.0)`; for a single-target project it is just `Foo`. The
    // TFM is the trailing `(...)` portion, or the empty string when
    // the suffix is absent. Project name and TFM come together so the
    // fail-closed check (`VerdictCompilations.CheckAll` ->
    // `VerdictCheck.CheckAcrossProjects`) treats all TFMs of one
    // project as one: every compilation of `Foo` carries project name
    // `Foo`, and the verdict holds only when every one of them matches.
    private static string ExtractTargetFramework(string projectName)
    {
        if (string.IsNullOrEmpty(projectName))
        {
            return string.Empty;
        }

        int openParen = projectName.LastIndexOf('(', StringComparison.Ordinal);
        if (openParen < 0 || projectName[^1] != ')')
        {
            return string.Empty;
        }

        if (openParen == projectName.Length - 1)
        {
            return string.Empty;
        }

        return projectName.Substring(openParen + 1, projectName.Length - openParen - 2);
    }

    // True when at least one verdict entry names an arch-owned rule ID
    // (the verdict pass has something to check).
    private static bool AnyArchOwnedVerdict(IReadOnlyList<VerdictEntry> verdictEntries)
    {
        foreach (VerdictEntry entry in verdictEntries)
        {
            if (ProfileRuleOwnership.IsArchOwned(entry.Rule))
            {
                return true;
            }
        }

        return false;
    }

    // True when at least one block-effect failing finding (the walk's
    // findings after the effect split, #512 item 5) is in a `.cs` file: it
    // can resolve to a symbol key, the only way a verdict can apply, and its
    // symbol and body hash go into the report (R-082). Warn-effect findings
    // never fail, so they alone do not start a pass; an arch-owned verdict
    // entry still does, to list it as expired when it no longer applies.
    private static bool AnyCsFinding(IReadOnlyList<ProfileFinding> blockingFindings)
    {
        foreach (ProfileFinding finding in blockingFindings)
        {
            if (finding.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
