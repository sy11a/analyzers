using System.Globalization;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Cli;

// The file-output writers of `sy11a-test mutate` (case 0002 M4, R-090,
// R-091, R-093). Two paths share the writer: the Stryker path and the
// empty / early-exit path.
internal static class MutationOutputWriter
{
    // The JSON output's default path under the repository root; a relative
    // `--output` resolves against the repository root.
    private const string DefaultRelativeOutputPath = "artifacts/sy11a-test/mutate.json";

    // Runs the survivor selection and writes the JSON + Markdown outputs.
    // A null selection is a tool failure; the caller exits 2.
    // `extraNotes` is appended to the per-project notes the selection
    // step returns; today only the interrupted-SIGTERM note (#246) uses
    // it, and it sits alongside the unrestored notes so the report keeps
    // the same shape regardless of how the run ended.
    public static async Task<int> WriteStrykerOutputAsync(
        string? output,
        IReadOnlyList<MutationRunResult> runs,
        IReadOnlyList<MutationRunSummary> runSummaries,
        IReadOnlyDictionary<string, string> productionDirectories,
        IReadOnlyList<TestProjectFacts> facts,
        ChangedLines? changedLines,
        IReadOnlyList<string> skippedLarge,
        string headSha,
        IReadOnlyList<ManifestModule> manifestModules,
        string? baseSha,
        string? baseRef,
        string repositoryRoot,
        IReadOnlyList<string>? extraNotes,
        CancellationToken cancellationToken)
    {
        MutationSelectionResult? selection = await MutationSelectionStep.RunAsync(
            runs,
            runSummaries,
            skippedLarge,
            productionDirectories,
            facts,
            manifestModules,
            changedLines,
            repositoryRoot,
            cancellationToken).ConfigureAwait(false);

        if (selection is null)
        {
            return 2;
        }

        IReadOnlyList<string> notes = extraNotes is null || extraNotes.Count is 0
            ? selection.Notes
            : [.. selection.Notes, .. extraNotes];

        return await WriteAllOutputAsync(
            output,
            headSha,
            baseSha,
            baseRef,
            selection.Survivors,
            selection.Counts,
            notes,
            selection.RunSummaries,
            selection.ModuleScores,
            selection.SkippedLarge,
            repositoryRoot,
            cancellationToken).ConfigureAwait(false);
    }

    // Writes JSON to a file and Markdown to stdout. The JSON path is
    // `--output` when given or the default; relative paths resolve under
    // root, and the resolution creates nothing — the directory and the
    // file both come with the write. The JSON goes through
    // `TreeReportFile.Write`, the link-safe write every report of #794
    // uses: the tree of the repository is untrusted, and a link below
    // its root — a directory on the way to the report, or the report
    // file itself — would carry the write outside it, so the path is
    // walked for links before anything is created and once more after.
    // #246's guarantees now come from TreeReportFile too: the bytes go
    // to a fresh temp file beside the target that is moved over it, so
    // a process ended mid-write never leaves a truncated JSON at the
    // output path, and a failed write leaves no temp file behind. A
    // workspace that cannot hold the file (a link on the path, a
    // tracked file named `artifacts`, a read-only checkout, a write
    // that does not go through) is a SY-WORKSPACE refusal: the message
    // goes to stderr, the Markdown goes to stdout all the same — an
    // agent reads the report either way — the last stdout line says
    // `json: none` with the reason, and the exit code is 2.
    // Internal for the empty-output early-exit path: a "nothing
    // affected" selection or no small/medium test projects writes the
    // same shape, with the four arrays empty and the per-status counts
    // at 0.
    internal static async Task<int> WriteAllOutputAsync(
        string? output,
        string headSha,
        string? baseSha,
        string? baseRef,
        IReadOnlyList<SelectedSurvivor> survivors,
        SurvivorCounts counts,
        IReadOnlyList<string> notes,
        IReadOnlyList<MutationRunSummary> runs,
        IReadOnlyList<MutationModuleScore> modules,
        IReadOnlyList<string> skippedLarge,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        string outputRelative = output ?? DefaultRelativeOutputPath;
        string outputFullPath = Path.GetFullPath(
            Path.IsPathFullyQualified(outputRelative) ? outputRelative : Path.Combine(repositoryRoot, outputRelative));

        string markdown = MutateMarkdownReport.Render(headSha, baseSha, baseRef, survivors, counts, runs, modules, notes, skippedLarge);

        TreeWriteRefusal? refusal = TreeReportFile.Write(
            outputFullPath,
            repositoryRoot,
            stream =>
            {
                MutateOutput.Write(stream, headSha, baseSha, baseRef, survivors, counts, notes, runs, modules, skippedLarge);
                stream.Flush();
            });
        if (refusal is not null)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: {SarifReportFile.WorkspaceProblemId}: {refusal.Message}", cancellationToken).ConfigureAwait(false);
            await Console.Out.WriteAsync(markdown.AsMemory(), cancellationToken).ConfigureAwait(false);
            await Console.Out.WriteLineAsync($"json: none ({refusal.Reason})", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        await Console.Out.WriteAsync(markdown.AsMemory(), cancellationToken).ConfigureAwait(false);
        await Console.Out.WriteLineAsync($"json: {outputFullPath}", cancellationToken).ConfigureAwait(false);

        await Console.Error.WriteLineAsync(
            ConsoleSummary(survivors.Count, counts, runs.Count, modules.Count, skippedLarge.Count, CultureInfo.InvariantCulture),
            cancellationToken)
            .ConfigureAwait(false);
        return 0;
    }

    // The single-line counts summary on stderr. Field order matches the
    // JSON shape; counts are always present.
    private static string ConsoleSummary(
        int survivorCount,
        SurvivorCounts counts,
        int runCount,
        int moduleCount,
        int skippedLargeCount,
        IFormatProvider formatProvider)
    {
        return string.Create(
            formatProvider,
            $"survivors: {survivorCount}, survivedMutants: {counts.SurvivedMutants}, survivedLines: {counts.SurvivedLines}, droppedByCap: {counts.DroppedByCap}, noFastTest: {counts.NoFastTest}, runs: {runCount}, modules: {moduleCount}, skipped large: {skippedLargeCount}");
    }
}
