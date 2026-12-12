using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Cli;

internal static class CheckCommand
{
    // The problem id of a failure nobody planned for (R-002): the run ends
    // with exit 2 and a report that names the exception.
    internal const string InternalProblemId = "SYG-INTERNAL";

    // Runs one check and writes its report. A failure the command line
    // found (a usage error, a directory that is not a git work tree) and a
    // failure the load found (a pull request that does not exist, no base
    // to compare against, a GitHub that cannot be reached, a git that
    // failed) are error reports.
    public static async Task<int> RunAsync(CheckOptions options, ToolProblem? failure, CancellationToken ct)
    {
        // The run reports under the root of the repository it belongs to.
        // When git named no root — a refused command line outside a work
        // tree, or a directory that is none — the run writes no default
        // report (issue #879): a fully qualified `--output` is still
        // written, with the directory the run started in as the boundary
        // of the walk, and the last line of stdout says there is no
        // SARIF. A run here carries a failure: the command line was
        // refused, or the directory was.
        if (options.RepositoryRoot is not { } repositoryRoot)
        {
            // The caller hands a run without a root only with a failure,
            // and the guard names that invariant where the report needs
            // it, instead of a `!`.
            if (failure is not { } unknownRootFailure)
            {
                throw new InvalidOperationException("a run without a work tree carries a failure");
            }

            return CheckReportWriter.Writer.WriteForUnknownRoot(
                BuildFailureReport(unknownRootFailure), options.Output, Directory.GetCurrentDirectory());
        }

        string outputFullPath = CheckReportWriter.Writer.ResolveOutputPath(options.Output, repositoryRoot);
        CheckReport report = failure is null
            ? await BuildReportGuardedAsync(options, repositoryRoot, ct).ConfigureAwait(false)
            : BuildFailureReport(failure);
        return CheckReportWriter.Writer.WriteAndReport(report, outputFullPath, repositoryRoot);
    }

    // R-002: an unexpected failure of the run (a command the read-only guard
    // refused, a git the shared library could not run, a parse that threw
    // an InvalidOperationException) is a gate error with a report, not a
    // crash that exits 2 with none.
    private static async Task<CheckReport> BuildReportGuardedAsync(CheckOptions options, string repositoryRoot, CancellationToken ct)
    {
        try
        {
            return await BuildReportAsync(options, repositoryRoot, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or AffectedException or GitReadException)
        {
            return BuildFailureReport(new ToolProblem(InternalProblemId, $"{ex.GetType().Name}: {ex.Message}"));
        }
    }

    // The report of a run that got its change: the findings of the rules,
    // the advisory signals, the rules that could not be checked (R-011) and
    // the problem that ended the run, when one did.
    //
    // A GitHub that could not be reached and was only skipped (R-011 at
    // pre-push and before create) is not a failure of the run: the rules
    // that need it are listed as not checked.
    private static async Task<CheckReport> BuildReportAsync(CheckOptions options, string repositoryRoot, CancellationToken ct)
    {
        // The one reader of the repository: the load of the change and the
        // read of the settings share it.
        IGitReader git = IGitReader.Create(repositoryRoot);

        // The settings come before the change: a broken settings file is
        // reported before GitHub is asked (with gh unreachable at local-ci
        // or merge, SYG-GH would otherwise hide it).
        GitSettingsLoad loadedSettings = await LoadSettingsAsync(git, options.Head, repositoryRoot, ct).ConfigureAwait(false);
        if (!loadedSettings.Succeeded(out GateSettings? settings, out ToolProblem? settingsProblem))
        {
            return BuildFailureReport(settingsProblem);
        }

        LoadedRun loaded = await LoadAsync(options, git, repositoryRoot, ct).ConfigureAwait(false);
        if (loaded.Load.Problem is { } problem)
        {
            return BuildFailureReport(problem);
        }

        GitChange change = loaded.Load.LoadedChange;

        // Whether the branch is already pushed (R-032): the fix of a
        // branch name renames a ref, so it is safe only while the branch
        // has never been pushed. A git that cannot answer is a failure of
        // the tool (SYG-GIT), like the settings read.
        //
        // A pull request that exists on GitHub is pushed by definition: its
        // head ref is on the remote, so the branch under check is pushed
        // and git is not asked about it.
        BranchPushedLoad pushed = change.PullRequest?.Number is not null
            ? new BranchPushedLoad(Pushed: true, Problem: null)
            : await LoadBranchPushedAsync(git, change.Branch, ct).ConfigureAwait(false);
        if (pushed.Problem is { } pushedProblem)
        {
            return BuildFailureReport(pushedProblem);
        }

        RunContext context = new(
            change,
            options.Point,
            loaded.GitHub,
            loaded.Load.GitHubUnavailable is null,
            repositoryRoot)
        {
            GitHubUnavailableReason = loaded.Load.GitHubUnavailable ?? RunContext.DefaultGitHubReason,
            Git = git,
            Settings = settings,
            ReleasePlease = loadedSettings.ReleasePlease,
            BranchPushed = pushed.Pushed,
        };

        RunResult result = await RuleRunner
            .RunAsync(RuleInfoTable.All, context, ct)
            .ConfigureAwait(false);

        return BuildRunReport(change, result, settings);
    }

    // The change the run looks at. GitHub is needed where a rule reads
    // live GitHub state (R-011): at local-ci and at merge a GitHub that
    // cannot be reached fails the run, at pre-push and before create it
    // only skips what needs it.
    private static async Task<LoadedRun> LoadAsync(CheckOptions options, IGitReader git, string repositoryRoot, CancellationToken ct)
    {
        GitChangeRequest request = new(
            options.Base,
            options.Head,
            options.Branch,
            options.Title,
            options.BodyText,
            options.PullRequest,
            options.Point is GatePoint.LocalCi or GatePoint.Merge);

        IGitHubReader gitHub = IGitHubReader.Create(repositoryRoot);
        GitChangeLoad load = await GitChangeLoader
            .LoadAsync(request, git, gitHub, ct)
            .ConfigureAwait(false);
        return new LoadedRun(load, gitHub);
    }

    // The settings of the repository come from the head commit under
    // check: the change is judged at that commit, so the file that
    // governs the check is the file of that commit and not a file of the
    // working tree (R-020). A file with a problem ends the run before a
    // rule runs.
    //
    // The settings file and the tracked paths are read from the commit
    // the change is judged at. A git that fails is a problem of the
    // settings (SY-SETTINGS) and not a crash of the run, so the shared
    // view turns it into the problem message and the report says what
    // could not be read.
    private static async Task<GitSettingsLoad> LoadSettingsAsync(IGitReader git, string head, string repositoryRoot, CancellationToken ct)
    {
        // The head is resolved here, ahead of the change load: the settings
        // are the ones of that commit. A head git cannot resolve is the
        // failure of the tool the load would report (SYG-GIT).
        string headSha;
        try
        {
            headSha = await git.ResolveShaAsync(head, ct).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            return GitSettingsLoad.Failed(new ToolProblem(GitChangeLoader.GitProblemId, ex.Message));
        }

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository
            .ReadAsync(repositoryRoot, headSha, ct)
            .ConfigureAwait(false);
        return read.HasProblem
            ? GitSettings.Failed("the settings of the head commit could not be read: " + read.Problem)
            : GitSettings.Load(read.Repository);
    }

    // The pushed state of the branch (R-032): whether the branch has ever
    // been pushed, and the problem that stopped the run when a git could
    // not answer. A branch that is not there (a detached HEAD) is not
    // pushed.
    private static async Task<BranchPushedLoad> LoadBranchPushedAsync(
        IGitReader git,
        string? branch,
        CancellationToken ct)
    {
        if (branch is null)
        {
            return new BranchPushedLoad(Pushed: false, Problem: null);
        }

        try
        {
            bool pushed = await git.IsBranchPushedAsync(branch, ct).ConfigureAwait(false);
            return new BranchPushedLoad(Pushed: pushed, Problem: null);
        }
        catch (GitReadException ex)
        {
            return new BranchPushedLoad(Pushed: false, Problem: BranchPushedProblem(ex));
        }
    }

    // The failure of a git that could not answer whether the branch is
    // already pushed: a failure of the tool (SYG-GIT), not a crash of the
    // run, so the report says what could not be read.
    private static ToolProblem BranchPushedProblem(Exception error)
    {
        return new ToolProblem(
            GitChangeLoader.GitProblemId,
            "the pushed state of the branch could not be read: " + error.Message);
    }

    // The report of the rules: the findings, the advisory signals and the
    // rules that could not be checked, with the run's own facts (the base
    // ref, the base sha and the paths the change touches) and the settings
    // the repository moved away from their defaults.
    private static CheckReport BuildRunReport(GitChange change, RunResult result, GateSettings settings)
    {
        CheckStatus status = StatusOf(result);
        List<string> changedFiles = [.. change.ChangedPaths.Select(path => path.Path)];
        List<ToolProblem> problems = [];
        if (result.Problem is { } problem)
        {
            problems.Add(problem);
        }

        return new CheckReport(
            status,
            CheckExitCodes.For(status),
            RulesForFindings(result.Findings),
            result.Findings,
            problems,
            Array.Empty<string>(),
            Run: new CheckRunInfo(
                "full",
                change.BaseRef,
                change.BaseSha,
                changedFiles,
                FullReason: null,
                SelectedProjects: null,
                BuildSeconds: null),
            Sections: new CheckReportSections(Settings: settings.Deviations, NotChecked: result.NotChecked, Advisory: result.Advisory));
    }

    // The status of the run: a problem ends it (exit 2, R-011), an error
    // finding makes it fail (exit 1), otherwise it is clean (exit 0). A
    // warning (SYG0116) is listed in the report and fails nothing (C-13).
    private static CheckStatus StatusOf(RunResult result)
    {
        if (result.Problem is not null)
        {
            return CheckStatus.Error;
        }

        return result.Findings.Any(static finding => string.Equals(finding.Level, "error", StringComparison.Ordinal))
            ? CheckStatus.Findings
            : CheckStatus.Clean;
    }

    // The rules the report names: the ones that produced findings, through
    // the one selection every rule table shares (`RuleInfo.FiredIn`, #914).
    private static IReadOnlyList<RuleInfo> RulesForFindings(IReadOnlyList<Finding> findings)
        => RuleInfo.FiredIn(RuleInfoTable.Infos, findings);

    private static CheckReport BuildFailureReport(ToolProblem failure)
    {
        return new CheckReport(
            CheckStatus.Error,
            CheckExitCodes.For(CheckStatus.Error),
            Array.Empty<RuleInfo>(),
            Array.Empty<Finding>(),
            [failure],
            Array.Empty<string>(),
            Run: null,
            Sections: new CheckReportSections(Settings: null, NotChecked: [], Advisory: []));
    }

    // The load of the change and the reader of GitHub it used: the rules
    // read GitHub through the same reader the load read the pull request
    // with.
    private sealed record LoadedRun(GitChangeLoad Load, IGitHubReader GitHub);

    // The pushed state of the branch and the problem that stopped the run
    // when a git could not answer.
    private sealed record BranchPushedLoad(bool Pushed, ToolProblem? Problem);
}
