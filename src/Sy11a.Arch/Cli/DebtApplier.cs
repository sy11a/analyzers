using System.Globalization;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.Cli;

// Splices the new `metric_debt` block into the original manifest
// text, parses the result, and re-evaluates metrics with the new
// entries. The decision is `Failed` when the file cannot be read,
// the splice does not parse, or the re-evaluation surfaces findings
// the run did not surface itself; `NotChanged` when the spliced
// text is byte-identical to the original (so no write happens);
// `Written` when the new text passes every check. The original
// file's UTF-8 BOM is detected up front so the writer can put it
// back; the line endings are detected by the splicer itself.
internal static class DebtApplier
{
    // The bound of the manifest read: architecture.yaml is kilobytes;
    // anything past this is no file the debt run should hold in memory.
    private const long MaxManifestBytes = 16L * 1024 * 1024;

    // `repositoryRoot` is the repository the manifest lives in: the
    // boundary of the depth of inheritance the re-evaluation measures
    // with. It is null when the caller does not know it: the boundary is
    // then unknown and every base is walked, as before the boundary existed.
    public static async Task<DebtApplyOutcome> ApplyAndValidateAsync(
        string manifestPath,
        IReadOnlyDictionary<string, LoadedProject> projectsByAssembly,
        IReadOnlyDictionary<string, LoadedSolution> solutionsByProject,
        DebtExecution execution,
        CancellationToken cancellationToken,
        string? repositoryRoot = null)
    {
        ReadResult? read = await TryReadOriginalAsync(manifestPath, WalkRootOf(manifestPath, repositoryRoot)).ConfigureAwait(false);
        if (read is null)
        {
            return new DebtApplyOutcome.Failed();
        }

        string originalText = read.Text;
        bool hasBom = read.HasBom;

        string newText = MetricDebtBlockSplicer.Splice(originalText, execution.Entries);
        if (string.Equals(originalText, newText, StringComparison.Ordinal))
        {
            return new DebtApplyOutcome.NotChanged();
        }

        if (!TryParseNewText(manifestPath, newText, out ArchitectureManifest? parsedManifest, out string? parseError))
        {
            await Console.Error.WriteLineAsync("sy11a-arch: the merged manifest does not parse: " + parseError, cancellationToken).ConfigureAwait(false);
            return new DebtApplyOutcome.Failed();
        }

        if (!DebtReEvaluator.ReEvaluate(projectsByAssembly, solutionsByProject, execution.Entries, execution.Report, repositoryRoot, cancellationToken))
        {
            await Console.Error.WriteLineAsync("sy11a-arch: the merged manifest would re-introduce findings beyond what was reported; refusing to write", cancellationToken).ConfigureAwait(false);
            return new DebtApplyOutcome.Failed();
        }

        // #880: the write goes through the shared link-safe write, so a
        // link on the manifest's way below the repository root — or a
        // checkout that cannot hold the file — is the one refusal of
        // every gate. The boundary of the walk is the repository the
        // manifest lives in, but only when the manifest really lives
        // in it (#880 review): a root the manifest sits outside of
        // would leave the walk nothing to check, so it then starts at
        // the manifest's own directory; a caller that does not know
        // the root gets the same start, and the file itself is walked
        // either way.
        string walkRoot = WalkRootOf(manifestPath, repositoryRoot);
        if (DebtManifestWriter.Write(manifestPath, newText, hasBom, walkRoot) is { } refusal)
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: could not write {manifestPath}: {refusal.Message}", cancellationToken).ConfigureAwait(false);
            return new DebtApplyOutcome.Failed();
        }

        return new DebtApplyOutcome.Written(parsedManifest!);
    }

    // The boundary of the link walk: the repository root when the
    // manifest lives in it, else the manifest's own directory — a root
    // the manifest sits outside of would check no segment at all.
    private static string WalkRootOf(string manifestPath, string? repositoryRoot)
    {
        string manifestDirectory = Path.GetDirectoryName(manifestPath)!;
        return repositoryRoot is not null && PathBoundary.IsAtOrUnder(manifestPath, repositoryRoot)
            ? repositoryRoot
            : manifestDirectory;
    }

    // #1220: the manifest is read through the shared link-safe read, under
    // the same root as its write: a FIFO planted at the name would block an
    // open by path before any refusal, and a link would be read through.
    private static async Task<ReadResult?> TryReadOriginalAsync(string manifestPath, string walkRoot)
    {
        TreeFileReadResult read = TreeFileRead.ReadRegular(manifestPath, walkRoot, MaxManifestBytes);
        if (read.Kind is TreeFileReadKind.Gone)
        {
            // Gone covers the file and a directory of its way alike; the
            // directory's own absence keeps its own wording. The write
            // carries no token: the read failed, so the line must reach
            // the operator even when the run was cancelled.
            string goneMessage = Directory.Exists(walkRoot)
                ? $"sy11a-arch: SY-MANIFEST: architecture.yaml disappeared at {manifestPath}; rerun debt"
                : $"sy11a-arch: could not read {manifestPath}: directory not found";
            await Console.Error.WriteLineAsync(goneMessage, CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        if (read.Kind is not TreeFileReadKind.Read)
        {
            await Console.Error.WriteLineAsync($"sy11a-arch: could not read {manifestPath}: {read.RefusalReason(MaxManifestBytes)}", CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        (string text, bool hasBom) = read.Utf8Text();
        return new ReadResult(text, hasBom);
    }

    private static bool TryParseNewText(string manifestPath, string newText, out ArchitectureManifest? parsed, out string? error)
    {
        ManifestParseResult result = ManifestParser.Parse(manifestPath, SourceText.From(newText));
        if (result.Success && result.Manifest is not null)
        {
            parsed = result.Manifest;
            error = null;
            return true;
        }

        parsed = null;
        List<string> lines = [];
        foreach (ManifestProblem problem in result.Problems.Take(20))
        {
            int line = problem.Span.Start.Line + 1;
            int col = problem.Span.Start.Character + 1;
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{line}:{col} {problem.Message}"));
        }

        error = string.Join("; ", lines);
        return false;
    }

    private sealed record ReadResult(string Text, bool HasBom);
}