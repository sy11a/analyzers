using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Settings;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.Cli;

// `sy11a-opsec check` (case 0013 R-002 to R-005): the run behind the command line. The
// protected list is read before anything is scanned (R-011: a wall that cannot see its list
// refuses), the index entries of the mode's paths are listed and their blob ids resolved
// (R-003), every blob is read through the one batched git and scanned whole - its text, its
// bytes, its path (R-004, R-012) - and the report is written through the shared flow with
// the run's header (R-013) and the REFUSE lines of the consumer exit-code contract (R-005).
internal static class CheckCommand
{
    // The problem ids of the run's own failures: a git read of the index or the blobs that
    // failed, a failure nobody planned for (R-002), and a shipped shape file the strict
    // loader refused (R-020). All three end the run with exit 2 and a report whose message
    // is masked before it is built.
    internal const string GitProblemId = "SYO-GIT";
    internal const string InternalProblemId = "SYO-INTERNAL";
    internal const string RulesProblemId = "SYO-RULES";

    // The mode that names a symbolic link's blob as the blob it is: the store holds the
    // link's target text as a plain blob, and the shared refusal of a link mode
    // (GitObjects.EnsureBlobReadable) guards the reads that would mistake a link's target
    // for the file content of its path - here the target text itself is the tracked content
    // under scan (R-004), read as the blob the batch serves and never followed on disk.
    private const string LinkTargetBlobMode = "100644";

    public static async Task<int> RunAsync(CheckOptions options, ToolProblem? failure, CancellationToken ct)
    {
        // The run reports under the root of the repository it scans. When git named no root -
        // a refused command line outside a work tree, or a target that is none - the run
        // writes no default report (#879): a fully qualified `--output` is still written,
        // with the directory the run started in as the boundary of the walk. A run here
        // carries a failure: the command line was refused, or the target was.
        //
        // A run that carries a failure never scans - the failure IS the run's outcome - but
        // it still shows paths (the `sarif:` line, the SARIF's SRCROOT, a SY-WORKSPACE
        // refusal - M4 of the review over #1300 + #1305), so the list is loaded for the
        // mask ahead of the write: one best-effort read, refused as quietly as it fails,
        // because the failure it cannot un-refuse is already the run's whole outcome.
        if (failure is { } refused)
        {
            await LoadFragmentsForMaskingAsync(ct).ConfigureAwait(false);
            return WriteRefused(options, refused);
        }

        if (options.RepositoryRoot is not { } repositoryRoot)
        {
            return WithoutRepositoryRoot(failure, options.Output);
        }

        BuiltReport built = await BuildReportGuardedAsync(options, repositoryRoot, ct).ConfigureAwait(false);
        return CheckReportWriter.Writer.WriteAndRefuse(built, options.Output, repositoryRoot);
    }

    // The list of a refused run, for the mask alone (M4): the fragments the run masks its
    // shown paths with - the `sarif:` line, the SARIF's SRCROOT, a SY-WORKSPACE refusal -
    // read best-effort the way the scanning run reads them, and the shapes of the shipped
    // file join them (n3 of the review over #1307): a shown path can hold what a shape
    // matches - a token, an email - beside the fragments, and the mask of a refused write
    // covers both. A list this read cannot deliver masks nothing: the run's own failure
    // stays its outcome, and the caller never sees a problem. The reads of one command
    // line land on the same file and register the same fragments, so a second caller of
    // the flow (the probe of CliRoot, then the refused write) reads it twice and masks
    // the same.
    internal static async Task LoadFragmentsForMaskingAsync(CancellationToken ct)
    {
        IReadOnlyList<ProtectedFragment>? fragments = await ProtectedListLoad.LoadForMaskingAsync(ct).ConfigureAwait(false);
        if (fragments is null)
        {
            return;
        }

        ProtectedText.Register(fragments);
        ProtectedText.RegisterShapes(OpsecRules.Embedded.Shapes);
    }

    // The failure-carrying write (the usage-error twin of RunAsync's own failure branch,
    // which is the one every refused run goes through - CliRoot.ReportUsageErrorAsync):
    // the list for the mask was loaded there, ahead of this write.
    private static int WriteRefused(CheckOptions options, ToolProblem failure)
    {
        if (options.RepositoryRoot is not { } repositoryRoot)
        {
            return WithoutRepositoryRoot(failure, options.Output);
        }

        return CheckReportWriter.Writer.WriteAndRefuse(Failure(failure), options.Output, repositoryRoot);
    }

    // The write of a run git named no work tree for: such a run always carries the failure
    // that refused it - the guard names that invariant where the report needs it, instead
    // of a `!` - and its report goes out with the start directory as the boundary.
    private static int WithoutRepositoryRoot(ToolProblem? failure, string? output)
    {
        if (failure is not { } unknownRootFailure)
        {
            throw new InvalidOperationException("a run without a work tree carries a failure");
        }

        return CheckReportWriter.Writer.WriteRefusing(FailureReport(unknownRootFailure), output);
    }

    // R-002: an unexpected failure of the run is a gate error with a masked report, not a
    // crash that exits 2 with none. The message is masked through the loaded fragments
    // before it reaches the problem: a git failure quotes paths, and a path of the index can
    // hold a protected fragment (the security code of case 0013).
    private static async Task<BuiltReport> BuildReportGuardedAsync(CheckOptions options, string repositoryRoot, CancellationToken ct)
    {
        try
        {
            return await BuildReportAsync(options, repositoryRoot, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failure(new ToolProblem(InternalProblemId, $"{ex.GetType().Name}: {ProtectedText.Detail(ex.Message)}"));
        }
    }

    // The report of a run that saw its list: the list first (R-011), then the scan. From the
    // moment the fragments are loaded, every text the run shows - a finding's path, a
    // problem's message, a REFUSE detail - goes through the mask of ProtectedText.
    private static async Task<BuiltReport> BuildReportAsync(CheckOptions options, string repositoryRoot, CancellationToken ct)
    {
        ProtectedListLoad.Outcome list = await ProtectedListLoad.LoadAsync(repositoryRoot, ct).ConfigureAwait(false);
        if (list is { Problem: { } listProblem })
        {
            // n2 of the review over #1307: the list is refused as a whole (R-011), but
            // the refused run still shows paths - the `sarif:` line, the SARIF's
            // SRCROOT - and the lines that parsed still name what must never show in
            // them: the best-effort masking read keeps those lines where the scanning
            // load refused them, and it reads the same file the refusal read.
            await LoadFragmentsForMaskingAsync(ct).ConfigureAwait(false);
            return Failure(listProblem);
        }

        IReadOnlyList<ProtectedFragment> fragments = list.Fragments
            ?? throw new InvalidOperationException("a list outcome carries either fragments or a problem");
        ProtectedText.Register(fragments);

        // The rule table, with the shape rules of the shipped file (R-020): a file the
        // strict loader refuses is SYO-RULES, exit 2 - never a run that carries on with a
        // shape silently missing.
        IReadOnlyList<IOpsecRule> rules;
        try
        {
            rules = RuleInfoTable.For(fragments);
        }
        catch (InvalidDataException ex)
        {
            return Failure(new ToolProblem(RulesProblemId, ProtectedText.Detail(ex.Message)));
        }

        // The shapes of the loaded table join the mask (R-013) right behind the fragments
        // (m2 of the review over #1300 + #1305), before the first word of the scan renders -
        // a settings refusal, a git failure, a listing that does not parse: from here every
        // shown path masks what the two shape rules find in it - a token, an address, an
        // email - beside the protected fragments, so the SARIF uri, the Markdown report and
        // the header never print a finding's own text out of a path (R-004).
        ProtectedText.RegisterShapes(OpsecRules.Embedded.Shapes);

        try
        {
            return await ScanAsync(options, repositoryRoot, rules, ct).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            return Failure(new ToolProblem(GitProblemId, ProtectedText.Detail(ex.Message)));
        }
    }

    // The scan of one run: the index entries of the mode (R-003), the settings of the index
    // read before anything is scanned (R-030, R-031: a settings file with a problem ends the
    // run, exit 2), then the rule table the run already loaded with its list (m2) and every
    // blob read through the one batched git and handed whole to the rules, each rule asked
    // first whether the settings exempt the file for its id (R-032), and the report of what
    // they found.
    private static async Task<BuiltReport> ScanAsync(CheckOptions options, string repositoryRoot, IReadOnlyList<IOpsecRule> rules, CancellationToken ct)
    {
        ScanLoad.Outcome load = await ScanLoad.LoadAsync(repositoryRoot, options.Staged, ct).ConfigureAwait(false);
        using BlobReader reader = new(repositoryRoot);
        OpsecSettings.Outcome settings = await OpsecSettings.LoadAsync(repositoryRoot, load.Index, reader, ct).ConfigureAwait(false);
        if (settings.Problem is { } settingsProblem)
        {
            return Failure(settingsProblem);
        }

        IReadOnlyList<SettingAllowPath> entries = settings.Entries
            ?? throw new InvalidOperationException("a settings outcome carries either entries or a problem");

        PathExemptions exemptions = new(entries);
        ScanOutcome outcome = await ScanFilesAsync(repositoryRoot, load.Set, rules, reader, exemptions, ct).ConfigureAwait(false);
        return Report(options, load.Set, rules, exemptions, outcome);
    }

    // Every blob of the scan, read and checked: one batch-check answers the sizes, one
    // batched reader serves every blob, and the rules see each file whole - its path, its
    // text, its bytes (R-004, R-012). The symbolic links come after the files: each link's
    // blob - its target path - is read through the same batch and scanned like a one-line
    // text file, never followed on disk (R-004). The gitlinks come first, paths alone: a
    // gitlink has no blob to read - the submodule's tree belongs to another repository -
    // but its path is tracked content (R-004), so the rules see the path with no content
    // beside it, and the header counts the skip. The counts are the header's (R-013).
    private static async Task<ScanOutcome> ScanFilesAsync(string repositoryRoot, ScanSet set, IReadOnlyList<IOpsecRule> rules, BlobReader reader, PathExemptions exemptions, CancellationToken ct)
    {
        List<Finding> findings = [];

        // The gitlinks' paths (R-004): no blob, no reader, no batch-check - only the path
        // under the rules, a hit a finding at 1:1 of the masked path.
        foreach (IndexEntry entry in set.Gitlinks)
        {
            CheckFile(new ScannedFile(entry.Path, ProtectedText.Mask(entry.Path), Text: null, Bytes: null), rules, exemptions, findings);
        }

        if (set.Blobs.Count is 0 && set.Symlinks.Count is 0)
        {
            return new ScanOutcome(findings, Scanned: 0, Binary: 0);
        }

        string[] oids = [.. set.Blobs.Concat(set.Symlinks).Select(static entry => entry.Oid).Distinct(StringComparer.Ordinal)];
        IReadOnlyDictionary<string, long> sizes = await BlobSizes.ReadAsync(repositoryRoot, oids, ct).ConfigureAwait(false);
        int scanned = 0;
        int binary = 0;
        foreach (IndexEntry entry in set.Blobs)
        {
            ScannedBlob content = await reader.ReadAsync(TreeEntryOf(entry, sizes, entry.Mode), ct).ConfigureAwait(false);
            scanned++;
            if (content.Text is null)
            {
                binary++;
            }

            CheckContent(entry, content, rules, exemptions, findings);
        }

        foreach (IndexEntry entry in set.Symlinks)
        {
            ScannedBlob target = await reader.ReadAsync(TreeEntryOf(entry, sizes, LinkTargetBlobMode), ct).ConfigureAwait(false);
            CheckContent(entry, target, rules, exemptions, findings);
        }

        return new ScanOutcome(findings, scanned, binary);
    }

    // One scanned object under the rules: the path as any report shows it (R-013: masked,
    // every matched span `***`), and the content handed whole to every rule the settings do
    // not exempt for it (R-032). A gitlink's file carries no content at all - only its
    // path, which is tracked content (R-004) with no blob beside it.
    private static void CheckContent(IndexEntry entry, ScannedBlob content, IReadOnlyList<IOpsecRule> rules, PathExemptions exemptions, ICollection<Finding> findings)
        => CheckFile(new ScannedFile(entry.Path, ProtectedText.Mask(entry.Path), content.Text, content.Bytes), rules, exemptions, findings);

    // The rules of one scanned file, each asked first whether the settings exempt the file
    // for its id (R-032) - the seam the shape rules of R-020 join.
    private static void CheckFile(ScannedFile file, IReadOnlyList<IOpsecRule> rules, PathExemptions exemptions, ICollection<Finding> findings)
    {
        foreach (IOpsecRule rule in rules)
        {
            // The rule iteration seam (R-032): a rule the settings exempt for this file
            // does not see it, and the entries that exempted it are said so in the
            // header. SYO0001 never holds - it answers false itself (decision 0015) -
            // so the wall always runs on every file.
            if (rule.IsExemptFor(file, exemptions))
            {
                exemptions.Note(file.Path, rule.Info.Id);
                continue;
            }

            rule.Check(file, findings);
        }
    }

    // The tree entry the batched reader judges: the index entry with the size the
    // batch-check answered for its object, named with the mode the read serves. An object
    // the store does not hold as a blob is a broken index - a refused read, never a skip.
    private static GitTreeEntry TreeEntryOf(IndexEntry entry, IReadOnlyDictionary<string, long> sizes, string mode)
    {
        if (!sizes.TryGetValue(entry.Oid, out long size))
        {
            throw new GitReadException($"git ls-files -s names the object {entry.Oid}, which the object store holds as no blob");
        }

        return new GitTreeEntry(mode, GitTreeEntryType.Blob, entry.Oid, size, entry.Path);
    }

    // The report of the scan: findings fail the run (exit 1), nothing scanned or nothing
    // found is clean (exit 0), and the header states the facts (R-005, R-013, R-032).
    private static BuiltReport Report(CheckOptions options, ScanSet set, IReadOnlyList<IOpsecRule> rules, PathExemptions exemptions, ScanOutcome outcome)
    {
        outcome.Findings.Sort(static (left, right) => CompareFindings(left, right));
        CheckStatus status = outcome.Findings.Count > 0 ? CheckStatus.Findings : CheckStatus.Clean;
        CheckReport report = new(
            status,
            CheckExitCodes.For(status),
            Rules: RuleInfo.FiredIn([.. rules.Select(static rule => rule.Info)], outcome.Findings),
            Findings: outcome.Findings,
            Problems: [],
            SourceLogs: [],
            Run: new CheckRunInfo(options.Mode, BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null),
            Sections: new CheckReportSections(Settings: null, NotChecked: [], Advisory: []));
        string header = RunHeader.Render(
            new RunFacts(options.Mode, outcome.Scanned, outcome.Binary, set.Gitlinks.Count, set.Symlinks.Count, exemptions.Entries));
        return new BuiltReport(report, header);
    }

    // The order of the findings in the report: by rule, then path, then location, so two runs
    // on the same index give the same file.
    private static int CompareFindings(Finding left, Finding right)
    {
        int order = string.CompareOrdinal(left.RuleId, right.RuleId);
        if (order is 0)
        {
            order = string.CompareOrdinal(left.Path, right.Path);
        }

        if (order is 0)
        {
            order = left.StartLine.CompareTo(right.StartLine);
        }

        return order is 0 ? left.StartColumn.CompareTo(right.StartColumn) : order;
    }

    private static BuiltReport Failure(ToolProblem failure)
        => new(FailureReport(failure), Header: string.Empty);

    private static CheckReport FailureReport(ToolProblem failure)
    {
        return new CheckReport(
            CheckStatus.Error,
            CheckExitCodes.For(CheckStatus.Error),
            Rules: [],
            Findings: [],
            Problems: [failure],
            SourceLogs: [],
            Run: null,
            Sections: new CheckReportSections(Settings: null, NotChecked: [], Advisory: []));
    }

    // What the scan found and what it saw: the findings and the header's counts.
    private sealed record ScanOutcome(List<Finding> Findings, int Scanned, int Binary);
}
