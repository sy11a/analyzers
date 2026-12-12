using Sy11a.Docs.Repository;
using Sy11a.Docs.Rules;
using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Docs.Cli;

// The check pipeline of `sy11a-docs` (case 0009 R-001, R-002, R-004, R-010):
// the run reads the repository through its git index, reads the settings of
// the repository and writes the report of the run.
internal static class DocsCheck
{
    // The value of the setting `loadSetParity` that makes the drift of the
    // two load sets a finding and not an advisory signal (R-083).
    private const string BlockChoice = "block";

    // The full check of a repository: every AI item of it is checked.
    //
    // The start directory is the root the caller names, or the directory the
    // run starts in. The root of the repository is what git reports, and the
    // report of the run lives under it. A run whose root of the repository
    // is unknown writes no SARIF (issue #702) unless the caller names a
    // fully qualified `--output`: the report goes to stdout without a file.
    //
    // The root git named is the root of the run even when the index of the
    // repository cannot be listed (#834): the SARIF of such a run is the
    // default one under that root, and the walk of the way to it is bounded
    // by that root.
    public static async Task<int> RunFullAsync(
        string? rootArgument,
        string? output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        string start = string.IsNullOrWhiteSpace(rootArgument)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(rootArgument);

        RepositorySnapshot snapshot;
        try
        {
            snapshot = await RepositorySnapshot.LoadAsync(start, ct).ConfigureAwait(false);
        }
        catch (RepositoryRootException ex)
        {
            return WriteKnownRootFailure(ex, output, stdout, stderr);
        }
        catch (Exception ex) when (ex is GitCliException)
        {
            return WriteUnknownRootFailure(ex, output, start, stdout, stderr);
        }

        return await RunAsync(snapshot, output, stdout, stderr, ct).ConfigureAwait(false);
    }

    // The failure of a listing of the index of a repository whose root git
    // named (#834): the report of the run names the failure of the listing,
    // the SARIF is the default one under the root git named, and the walk of
    // the way to it is bounded by that root — not by the start directory.
    private static int WriteKnownRootFailure(
        RepositoryRootException ex,
        string? output,
        TextWriter stdout,
        TextWriter stderr)
        => WriteToolFailure("SY-GIT", GitFailureMessage(ex.Failure), output, ex.Root, stdout, stderr);

    // The failure of a repository whose root is unknown (R-005): git failed
    // before it named a root, or the start directory holds no repository. The
    // failure of a listing of the index comes above, for the root git named
    // is known then (#834). A run whose root is unknown writes no SARIF
    // (issue #702) unless the caller names a fully qualified `--output`: a
    // relative one has no root to be relative to. The report of the run
    // names the problem, and the run stops with exit 2.
    private static int WriteUnknownRootFailure(
        Exception ex,
        string? output,
        string start,
        TextWriter stdout,
        TextWriter stderr)
    {
        ToolProblem problem = new("SY-GIT", GitFailureMessage(ex));
        CheckReport report = ToolFailureReport(problem);
        ReportProblem(problem, stderr);

        // No SARIF unless the caller names a fully qualified
        // `--output`, which is written with the start directory as
        // the boundary of the walk.
        return DocsReportWriter.WriteForUnknownRoot(report, output, start, stdout, stderr);
    }

    // The run over a repository that could be read. The settings come first
    // (R-010): a settings file the loader refuses stops the check with exit
    // 2, so a typo in the settings of a repository never loosens a setting
    // silently.
    private static async Task<int> RunAsync(
        RepositorySnapshot snapshot,
        string? output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        SettingsLoadResult loaded;
        try
        {
            IndexSettingsRepository view = await IndexSettingsRepository.CreateAsync(snapshot, ct).ConfigureAwait(false);
            loaded = SettingsLoader.Load(view, DocsSettings.Section);
        }
        catch (GitCliException ex)
        {
            // The blob of the settings file could not be read: the repository
            // could not be read, and the report says so.
            return WriteToolFailure("SY-GIT", GitFailureMessage(ex), output, snapshot.Root, stdout, stderr);
        }

        if (loaded.IsError)
        {
            return WriteSettingsFailure(loaded.Errors, output, snapshot.Root, stdout, stderr);
        }

        return await WriteFullReportAsync(snapshot, loaded.Settings!, output, stdout, stderr, ct).ConfigureAwait(false);
    }

    // The check of a repository and the report of it: the rules read the
    // repository, and the report of the run holds what the rules found.
    private static async Task<int> WriteFullReportAsync(
        RepositorySnapshot snapshot,
        GateSettings settings,
        string? output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        IReadOnlyList<Finding> findings;
        IReadOnlyList<AdvisorySignal> advisory;
        try
        {
            // The listing of the files below the tracked directory links is
            // built before the inventory and the rules read the repository
            // (#781): the walk is bounded, and a repository over a bound
            // stops the run.
            await snapshot.LoadLinkedAsync(ct).ConfigureAwait(false);

            // The inventory of the AI items is built here, because the rules read
            // it (R-035); the knowledge root is the one the settings name, or
            // the one the repository holds (R-033).
            string? knowledgeRoot = KnowledgeRoot.Detect(snapshot, settings.GetPath("knowledgeRoot"));
            IReadOnlyDictionary<string, AiCollection> inventory = await AiInventory
                .BuildAsync(snapshot, knowledgeRoot, EntryFiles.OpencodeNames, ct)
                .ConfigureAwait(false);

            (findings, advisory) = await CheckRulesAsync(snapshot, settings, inventory, ct).ConfigureAwait(false);
        }
        catch (GitCliException ex)
        {
            // A rule or the linked listing reads the blobs of the repository
            // through git: the repository could not be read, and the report
            // says so.
            return WriteToolFailure("SY-GIT", GitFailureMessage(ex), output, snapshot.Root, stdout, stderr);
        }
        catch (PatternException ex)
        {
            // A pattern of the repository could not be matched or read: the
            // report says so, and the run stops with exit 2.
            return WriteToolFailure("SY-PATTERN", ex.Message, output, snapshot.Root, stdout, stderr);
        }
        catch (LinkedPathsLimitException ex)
        {
            // The directory links of the repository list more linked
            // paths, spell more characters of them, or hold more bytes
            // of target texts than the bounds of the listing (#781):
            // a repository is untrusted input, the listing is never
            // truncated, the report says which bound was passed, and
            // the run stops with exit 2.
            return WriteToolFailure("SY-LINKS", ex.Message, output, snapshot.Root, stdout, stderr);
        }

        CheckReport report = FullReport(findings, advisory, settings);

        return Write(report, output, snapshot.Root, stdout, stderr);
    }

    // The report of a full run: the findings in the order of the reference
    // (R-002) and the rules that produced them, the settings that differ
    // from their default (R-004) and the advisory signals.
    private static CheckReport FullReport(
        IReadOnlyList<Finding> findings,
        IReadOnlyList<AdvisorySignal> advisory,
        GateSettings settings)
    {
        findings = FindingOrder.Sort(findings);

        CheckStatus status = findings.Count is 0 ? CheckStatus.Clean : CheckStatus.Findings;
        return new(
            status,
            CheckExitCodes.For(status),
            Rules: DocsRuleTable.For(findings),
            Findings: findings,
            Problems: Array.Empty<ToolProblem>(),
            SourceLogs: Array.Empty<string>(),
            Run: FullRun(),
            Sections: new CheckReportSections(
                Settings: settings.Deviations,
                NotChecked: null,
                Advisory: advisory));
    }

    // The report of a run that could not check the repository because a tool
    // problem stopped it: the problem is a notification of the SARIF run, and
    // the exit code is 2 (R-002).
    private static int WriteToolFailure(
        string id,
        string message,
        string? output,
        string root,
        TextWriter stdout,
        TextWriter stderr)
    {
        ToolProblem problem = new(id, message);
        CheckReport report = ToolFailureReport(problem);

        ReportProblem(problem, stderr);
        return Write(report, output, root, stdout, stderr);
    }

    // The error report of a run that a tool problem stopped: the problem is
    // its one notification, and the exit code is 2 (R-002). The caller picks
    // the writer: the root of the repository may be unknown, and then the
    // report goes out without a SARIF file.
    private static CheckReport ToolFailureReport(ToolProblem problem)
    {
        return new(
            CheckStatus.Error,
            CheckExitCodes.ToolFailure,
            Rules: Array.Empty<RuleInfo>(),
            Findings: Array.Empty<Finding>(),
            Problems: [problem],
            SourceLogs: Array.Empty<string>(),
            Run: FullRun(),
            Sections: null);
    }

    // The report of a run that could not read the settings of the repository
    // (R-010): one problem per error of the loader, and the exit code is 2.
    private static int WriteSettingsFailure(
        IReadOnlyList<SettingsError> errors,
        string? output,
        string root,
        TextWriter stdout,
        TextWriter stderr)
    {
        List<ToolProblem> problems = [];
        foreach (SettingsError error in errors)
        {
            problems.Add(new ToolProblem("SY-SETTINGS", SettingsProblems.Message(error)));
        }

        CheckReport report = new(
            CheckStatus.Error,
            CheckExitCodes.ToolFailure,
            Rules: Array.Empty<RuleInfo>(),
            Findings: Array.Empty<Finding>(),
            Problems: problems,
            SourceLogs: Array.Empty<string>(),
            Run: FullRun(),
            Sections: null);

        foreach (ToolProblem problem in problems)
        {
            ReportProblem(problem, stderr);
        }

        return Write(report, output, root, stdout, stderr);
    }

    // The rules of the run (case 0009): they read the repository snapshot,
    // the inventory of the AI items and the settings of the repository. The
    // entry-file rule checks the form of the entry files, the import rule
    // the `@` imports of every entry file a session may load (SYD0005), the
    // `instructions` rule the entries of `opencode.json` (SYD0007), the
    // link rule the links of the AI items (SYD0006) and the session-set
    // rule the size of the two session start sets (SYD0003), the cut-offs
    // of the harnesses (SYD0004) and the drift between the two start sets
    // (SYD0016).
    //
    // The findings come back in the order of the rules that found them,
    // and the caller sorts them (R-002).
    private static async Task<(IReadOnlyList<Finding> Findings, IReadOnlyList<AdvisorySignal> Advisory)> CheckRulesAsync(
        RepositorySnapshot snapshot,
        GateSettings settings,
        IReadOnlyDictionary<string, AiCollection> inventory,
        CancellationToken ct)
    {
        EntryFileResult entryFiles = await EntryFileRule
            .CheckAsync(snapshot, inventory, settings.GetChoice("claudeMdForm"), ct)
            .ConfigureAwait(false);

        List<Finding> findings = [.. entryFiles.Findings];

        // The advisory signals of the run: the signals of the entry-file
        // rule first, the signals of the `instructions` rule after them
        // and the signals of the drift between the two start sets last.
        List<AdvisorySignal> advisory = [.. entryFiles.Advisory];

        // The closures of the run: every closure is resolved once, and
        // every rule that reads a closure reads the result of the run.
        ImportClosures closures = new(snapshot);

        // The `@` imports of every entry file a session may load are
        // SYD0005's findings: the entry file of the root of the
        // repository at the start of a session, and the entry file of a
        // directory below it when the session reaches that directory. The
        // imports that do not resolve are the findings.
        findings.AddRange(await ImportRule
            .CheckAsync(snapshot, closures, inventory, entryFiles.LinkFindingPaths, ct)
            .ConfigureAwait(false));

        // The `instructions` of `opencode.json` name the files of the
        // opencode start set, so this rule comes before the start-set rule.
        InstructionsResult instructions = await InstructionsRule.CheckAsync(snapshot, ct).ConfigureAwait(false);
        findings.AddRange(instructions.Findings);
        advisory.AddRange(instructions.Advisory);

        // The start sets of the two harnesses: the findings of the sets
        // that are over their budget, the findings of the cut-offs of the
        // harnesses and the findings or the advisory signals of the drift
        // between them.
        SessionSetLimits limits = new(
            ClaudeBudget: settings.GetInt("sessionBudgetBytes.claude"),
            OpencodeBudget: settings.GetInt("sessionBudgetBytes.opencode"),
            BlockDrift: settings.GetChoice("loadSetParity") == BlockChoice);

        SessionSetResult session = await SessionSetChecks
            .CheckAsync(snapshot, closures, inventory, instructions, limits, ct)
            .ConfigureAwait(false);

        findings.AddRange(session.Findings);
        advisory.AddRange(session.Advisory);

        // The links of the AI items: a link that names no file of the repository is SYD0006.
        findings.AddRange(await LinkRule.CheckAsync(snapshot, closures, inventory, ct).ConfigureAwait(false));

        return (findings, advisory);
    }

    // The report of a full run: no base, no changed files, no selected
    // projects, no build.
    private static CheckRunInfo FullRun()
        => new(Mode: "full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null);

    // The report of the run: the SARIF file under the root of the repository
    // (or the path the caller names) and the Markdown on stdout.
    private static int Write(CheckReport report, string? output, string root, TextWriter stdout, TextWriter stderr)
    {
        string outputPath = DocsReportWriter.ResolveOutputPath(output, root);
        return DocsReportWriter.WriteAndReport(report, outputPath, root, stdout, stderr);
    }

    // The problem of the run, as the human reads it on stderr. The report
    // itself is on stdout, next to the path of the SARIF file.
    private static void ReportProblem(ToolProblem problem, TextWriter stderr)
        => stderr.WriteLine("sy11a-docs: " + problem.Id + ": " + problem.Message);

    // What failed and what git said about it: the command that failed and
    // the first line of its stderr. An index entry in no known form has no
    // command and no stderr: its own message is what there is.
    private static string GitFailureMessage(Exception ex)
    {
        if (ex is not GitCliException git)
        {
            return ex.Message;
        }

        string detail = FirstLine(git.StandardError);
        if (detail.Length is 0)
        {
            // Git wrote nothing: the message of the exception names the
            // command and the reason on its own.
            return git.Message;
        }

        return "git " + string.Join(' ', git.Arguments) + ": " + detail;
    }

    // The first line of a text that has one: git writes its complaint on one
    // line, and the report names the complaint, not the whole output.
    private static string FirstLine(string text)
    {
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return string.Empty;
    }
}
