using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Catalog;
using Sy11a.Arch.Cli;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Pack;

// The diff arm of `pack` (case 0005 P4, R-004). The command resolves
// the change set exactly as `check --affected` does
// (`GitChanges.GetAsync` + `GetChangedLinesAsync`, both wrapped in
// `AffectedException` -> exit 2 with the cause on stderr prefixed
// `sy11a-arch: `), filters the changed files to the `.cs` documents
// of the loaded solution (deleted files and files outside the
// solution are skipped silently), runs the touched-set, advisory and
// jscpd steps the brief asks for, and renders the four-section review
// pack through `PackOutput.BuildForPackDiff`.
//
// The pack writes nothing to disk: the install step runs the same installer
// `check` runs and reports a failure on stderr with no SARIF write, and
// the jscpd runs to `Path.GetTempPath()` like `check`'s. The header
// line records ` | diff <base ref> <base sha, first 12 characters>`
// so two runs on the same tree print the same bytes.
//
// With no changed `.cs` file in the solution the output is just the
// header plus `- no changed C# files in the solution` (no jscpd run);
// see `WriteNoChangedFilesAsync`. The empty-state wording is the only
// exception to `PackRenderer.Render`'s section rendering, and the
// rule applies only here, so the path is local to `PackDiff` and
// does not change `PackRenderer`.
internal static class PackDiff
{
    private const string NoChangedCsLine = "- no changed C# files in the solution";

    public static async Task<int> RunAsync(
        LoadCommandResult.Ready ready,
        string repositoryRoot,
        string? baseRefOverride,
        bool profileMode,
        CancellationToken cancellationToken)
    {
        DiffContext context = new() { ProfileMode = profileMode };

        int? prepExit = await TryPrepareAsync(context, repositoryRoot, baseRefOverride, cancellationToken).ConfigureAwait(false);
        if (prepExit is not null)
        {
            return prepExit.Value;
        }

        int? buildExit = await TryBuildAsync(context, ready, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (buildExit is not null)
        {
            return buildExit.Value;
        }

        await RenderAsync(context, ready, repositoryRoot, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    // Steps 0 to 2 of the diff pack: load the embedded catalog (R-034,
    // R-050), resolve the change set, then resolve its changed lines.
    // Each step exits 2 on failure with the cause on stderr. The
    // catalog load runs ahead of every other step so a schema failure
    // is reported before the touched-set build is paid for.
    private static async Task<int?> TryPrepareAsync(
        DiffContext context,
        string repositoryRoot,
        string? baseRefOverride,
        CancellationToken cancellationToken)
    {
        int? catalogExit = await TryLoadCatalogAsync(context).ConfigureAwait(false);
        if (catalogExit is not null)
        {
            return catalogExit.Value;
        }

        int? changeSetExit = await TryResolveChangeSetAsync(context, repositoryRoot, baseRefOverride, cancellationToken).ConfigureAwait(false);
        return changeSetExit ?? await TryResolveChangedLinesAsync(context, repositoryRoot, cancellationToken).ConfigureAwait(false);
    }

    // Steps 3 and 4: filter the change set to the solution's `.cs`
    // documents, build the touched set, install jscpd, run the
    // advisory jscpd invocation, and compute the structural
    // candidates. The no-changed-files exit is the empty-state path
    // for a clean tree.
    private static async Task<int?> TryBuildAsync(
        DiffContext context,
        LoadCommandResult.Ready ready,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        // The touched files of the diff pack: the changed `.cs` files
        // that are documents of the loaded solution. Deleted files
        // and files outside the solution are skipped silently.
        context.TouchedPaths = FilterToSolutionDocuments(context.ChangedLines!, ready.Loaded.Solution, repositoryRoot, cancellationToken);

        if (context.TouchedPaths.Count is 0)
        {
            await WriteNoChangedFilesAsync(context.ChangeSet!.BaseRef, context.ChangeSet.BaseSha, context.ProfileMode).ConfigureAwait(false);
            return 0;
        }

        int? setExit = await TryBuildTouchedSetAsync(context, ready.Loaded.Solution, repositoryRoot, cancellationToken).ConfigureAwait(false);
        if (setExit is not null)
        {
            return setExit.Value;
        }

        // The install step: the pinned jscpd binary is installed as `check` installs it.
        // A failure is printed on stderr with the `sy11a-arch: ` prefix and no file is
        // written; the command exits 2.
        JscpdInstallResult installResult = await JscpdInstaller.EnsureInstalledAsync(JscpdPolicy.ResolvePlatform(), cancellationToken).ConfigureAwait(false);
        if (!installResult.Succeeded)
        {
            await Console.Error.WriteLineAsync(
                "sy11a-arch: SY-JSCPD: " + (installResult.FailureMessage ?? "jscpd is not installed"),
                cancellationToken).ConfigureAwait(false);
            return 2;
        }

        int? jscpdExit = await TryRunJscpdAsync(context, ready.Loaded.Solution, repositoryRoot, installResult, cancellationToken).ConfigureAwait(false);
        if (jscpdExit is not null)
        {
            return jscpdExit.Value;
        }

        // The D21 walk (R-042) uses the same `ChangedLines` the
        // advisory section keys on; the brief explicitly names this
        // overload so the worker's "Reuse" path (root type ids) and
        // the reviewer's "Advisory" path (changed lines) stay
        // distinct.
        context.Candidates = StructuralCandidates.Compute(
            ready.Loaded, context.ChangedLines!, repositoryRoot, cancellationToken);

        return null;
    }

    // The final render step: rules + debt + advisory + catalog
    // suggestions, in `PackOutput.BuildForPackDiff`'s fixed order,
    // within `PackPolicy.BudgetTokens`. The diff header carries the
    // base ref and the first 12 hex characters of the base sha.
    private static async Task RenderAsync(DiffContext context, LoadCommandResult.Ready ready, string repositoryRoot, CancellationToken cancellationToken)
    {
        RuleEngine engine = new(ready.Manifest);
        IReadOnlyList<PackItem> unmarkedShapes = await UnmarkedShapeBuilder.ComputeAsync(
            context.TouchedSet!.Set,
            ready.Loaded,
            ready.Manifest,
            repositoryRoot,
            cancellationToken).ConfigureAwait(false);
        PackDiffInputs inputs = new(
            context.TouchedSet!.Set,
            ready.Manifest,
            engine,
            TestOnTestClones.Exclude(context.Jscpd!.AdvisoryClones, ready.Loaded, repositoryRoot),
            context.Candidates!,
            unmarkedShapes,
            context.CatalogEntries!,
            ready.Loaded,
            context.ChangeSet!.BaseRef,
            context.ChangeSet.BaseSha,
            context.ProfileMode,
            RepositoryRoot: repositoryRoot);
        string output = PackOutput.BuildForPackDiff(inputs, cancellationToken);
        await Console.Out.WriteAsync(output, cancellationToken).ConfigureAwait(false);
    }

    // The catalog loader's step: embedded resources, validated by the
    // schema. An invalid entry is a tool failure (R-050): each error
    // is written to stderr prefixed `sy11a-arch: ` and the command
    // exits 2, matching the `GitChanges` step's failure shape.
    private static async Task<int?> TryLoadCatalogAsync(DiffContext context)
    {
        CatalogLoadResult result = CatalogLoader.LoadEmbedded();
        foreach (string error in result.Errors)
        {
            await Console.Error.WriteLineAsync("sy11a-arch: " + error, CancellationToken.None).ConfigureAwait(false);
        }

        if (result.Errors.Count > 0)
        {
            return 2;
        }

        context.CatalogEntries = result.Entries;
        return null;
    }

    // Step 1: resolve the change set the way `check --affected` does.
    private static async Task<int?> TryResolveChangeSetAsync(DiffContext context, string repositoryRoot, string? baseRefOverride, CancellationToken cancellationToken)
    {
        try
        {
            context.ChangeSet = await GitChanges.GetAsync(repositoryRoot, baseRefOverride, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (AffectedException ex)
        {
            // The catch reports a failure, so the line carries no token:
            // it must reach the operator even when the run was cancelled.
            await Console.Error.WriteLineAsync("sy11a-arch: " + ex.Message, CancellationToken.None).ConfigureAwait(false);
            return 2;
        }
    }

    // Step 2: the line ranges of the resolved change set. The
    // `ChangeSet.BaseSha` argument picks the merge-base git computed
    // for `--affected`; the diff goes from that ref to the working tree.
    // Renames are detected (-M): a file moved with `git mv` counts by
    // its edited head lines under its new path (#730), so the jscpd
    // advisory and the structural candidates see only the edits; a pure
    // rename keeps its path in the touched set. An unstaged plain `mv`
    // is paired too (#731); past `diff.renameLimit` and below git's 50%
    // similarity the new path stays whole-file: fail-closed.
    private static async Task<int?> TryResolveChangedLinesAsync(DiffContext context, string repositoryRoot, CancellationToken cancellationToken)
    {
        try
        {
            context.ChangedLines = await GitChanges.GetChangedLinesPairingMovesAsync(repositoryRoot, context.ChangeSet!.BaseSha, "sy11a-arch-pack-", cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (AffectedException ex)
        {
            // #1388: a sandbox refusal of the diff's temp root names its id.
            string id = ex.ProblemIdOr(string.Empty);
            await Console.Error.WriteLineAsync($"sy11a-arch: {(id.Length > 0 ? id + ": " : string.Empty)}{ex.Message}", CancellationToken.None).ConfigureAwait(false);
            return 2;
        }
    }

    // Step 3: build the touched set. The builder's `workingDirectory`
    // is the repository root, so a repo-relative argument
    // (`src/Sy11a.Arch/Pack/X.cs`) becomes the absolute path
    // `<repoRoot>/src/...` and matches `documentsByPath` exactly. A
    // pre-filter already removed deleted files and files outside the
    // solution, so the builder should never reach its "not a file or
    // namespace" branch — but if it does, the failure wording stays.
    private static async Task<int?> TryBuildTouchedSetAsync(DiffContext context, Solution solution, string repositoryRoot, CancellationToken cancellationToken)
    {
        BuildOutcome outcome = await TouchedSetBuilder.BuildAsync(
            solution,
            repositoryRoot,
            workingDirectory: repositoryRoot,
            context.TouchedPaths!,
            cancellationToken).ConfigureAwait(false);
        if (outcome is BuildOutcome.Ok ok)
        {
            context.TouchedSet = ok;
            return null;
        }

        BuildOutcome.Failure failure = (BuildOutcome.Failure)outcome;
        await Console.Error.WriteLineAsync(failure.Message, cancellationToken).ConfigureAwait(false);
        if (failure.Hint is not null)
        {
            await Console.Error.WriteLineAsync(failure.Hint, cancellationToken).ConfigureAwait(false);
        }

        return 2;
    }

    // Step 4: collect the source list and run the advisory jscpd invocation
    // (`--baseline-from-ref` plus `--max-gap-lines`) through `JscpdPass.RunAdvisoryAsync`.
    // The review pack needs only the Type 3 list (`RunAffectedAsync` returns more than
    // the review pack consumes, so the gate run would be a second jscpd invocation the
    // review pack never reads); `pack --diff` pays for one jscpd run, not two.
    private static async Task<int?> TryRunJscpdAsync(DiffContext context, Solution solution, string repositoryRoot, JscpdInstallResult install, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> sources = await JscpdSources.CollectAsync(solution, repositoryRoot, cancellationToken).ConfigureAwait(false);
        JscpdAdvisoryResult jscpdResult = await JscpdPass.RunAdvisoryAsync(
            repositoryRoot,
            sources,
            context.ChangeSet!.BaseRef,
            context.ChangedLines!,
            install.Platform!,
            install.ExecutablePath,
            cancellationToken).ConfigureAwait(false);
        if (jscpdResult.Succeeded)
        {
            context.Jscpd = jscpdResult;
            return null;
        }

        await Console.Error.WriteLineAsync(
            "sy11a-arch: SY-JSCPD: " + jscpdResult.FailureMessage,
            cancellationToken).ConfigureAwait(false);
        return 2;
    }

    private static List<string> FilterToSolutionDocuments(
        ChangedLines changedLines,
        Solution solution,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        Dictionary<string, List<Document>> documentsByPath =
            TouchedSetBuilder.BuildDocumentIndex(solution, cancellationToken);

        List<string> touched = [];
        foreach (string file in changedLines.Files.Keys)
        {
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string key = TouchedSetBuilder.IndexKey(file, repositoryRoot);
            if (documentsByPath.ContainsKey(key))
            {
                touched.Add(file);
            }
        }

        // The `ChangedLines.Files` iteration order is the source's own;
        // an ordinal sort gives `TouchedSetBuilder` and the touched set
        // a stable input.
        touched.Sort(StringComparer.Ordinal);
        return touched;
    }

    // The empty-state render: a single line item under the diff
    // header, with no section heading, no rules, no debt. The command
    // exits 0 here — a clean tree is not an error.
    private static async Task WriteNoChangedFilesAsync(string baseRef, string baseSha, bool profileMode)
    {
        string header = PackHeader.FormatDiff(
            PackPolicy.BudgetTokens,
            EmbeddedPackageVersion.PackageVersion,
            JscpdPolicy.Version,
            baseRef,
            baseSha,
            profileMode);
        await Console.Out.WriteAsync(header + "\n", CancellationToken.None).ConfigureAwait(false);
        await Console.Out.WriteAsync(NoChangedCsLine + "\n", CancellationToken.None).ConfigureAwait(false);
    }

    // The step outputs the helpers share across `RunAsync`:
    // accumulating them in a record keeps each helper signature short
    // and lets `RunAsync` sequence the steps as a list of awaited
    // calls. The record is mutable so each `Try...` helper writes the
    // value it produced; downstream steps read it.
    private sealed class DiffContext
    {
        public ChangeSet? ChangeSet { get; set; }

        public ChangedLines? ChangedLines { get; set; }

        public List<string>? TouchedPaths { get; set; }

        public BuildOutcome.Ok? TouchedSet { get; set; }

        public JscpdAdvisoryResult? Jscpd { get; set; }

        public IReadOnlyList<StructuralCandidate>? Candidates { get; set; }

        public IReadOnlyList<CatalogEntry>? CatalogEntries { get; set; }

        public bool ProfileMode { get; set; }
    }
}
