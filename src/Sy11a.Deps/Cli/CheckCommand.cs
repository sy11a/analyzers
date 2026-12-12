using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using Sy11a.Deps.Inputs;
using Sy11a.Deps.Mirror;
using Sy11a.Deps.Rules;
using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Deps.Cli;

// `sy11a-deps check --full|--affected` (case 0011 R-010): the dependencies
// and the platform of a change, read from git objects at the base and the
// head. This slice parses the command line, resolves the repository root,
// runs the host comparison (R-061: an overdue host finding blocks every
// task on the host, so every run answers for the platform it runs on) and
// reads the head's projects whole from git objects — SYV0022, their target
// frameworks against the same mirror, with SYV-TFM for what cannot be read
// (R-062). The head's settings are loaded from the same head commit
// (`deps.tfm.excludeProjects`, plan ruling "Excluded projects"), so the
// file that governs the check is the file of that commit (decision 0010).
// The dependencies come with the later slices.
internal static class CheckCommand
{
    // The one command the run makes here: the root of the work tree the
    // current directory is in (R-005: the runner's allow-list holds it).
    private static readonly IReadOnlyList<string> _revParseTopLevel = ["rev-parse", "--show-toplevel"];

    public static Command Build(TimeProvider time, MirrorOptions mirror, HostOptions host)
    {
        Option<bool> full = new("--full")
        {
            Description = "Check the whole repository",
        };
        Option<bool> affected = new("--affected")
        {
            Description = "Check only what the change touches (vs --base or the default branch's remote ref)",
        };
        Option<string?> baseRef = new("--base")
        {
            Description = "Git ref the head is compared against (default: the merge base with the default branch's remote ref)",
        };
        Option<string?> head = new("--head")
        {
            Description = "Git ref of the head side (default: HEAD)",
        };
        Option<string?> output = new("--output", "-o")
        {
            Description = "Path of the SARIF report",
        };

        Command command = new("check", "Check the target frameworks of the change's head and the platform of the host it runs on (the dependencies come with the later slices)")
        {
            full,
            affected,
            baseRef,
            head,
            output,
        };

        command.SetAction(new CheckAction(full, affected, baseRef, head, output, time, mirror, host).Invoke);

        return command;
    }

    // The action of the check command: the body of the check, with the
    // options it reads. The closure holds the eight of them, so the
    // command wires the action itself — an action that only awaits a
    // method of its own would be an async state machine with nothing to
    // do — and the action is an anonymous function, not a method group
    // (RCS1207).
    private sealed class CheckAction(
        Option<bool> full,
        Option<bool> affected,
        Option<string?> baseRef,
        Option<string?> head,
        Option<string?> output,
        TimeProvider time,
        MirrorOptions mirror,
        HostOptions host)
    {
        public Func<ParseResult, CancellationToken, Task<int>> Invoke
        {
            get
            {
                return async (parseResult, cancellationToken) =>
                {
                    ToolProblem? failure = Validate(parseResult, full, affected, baseRef, head);

                    // The repository the run belongs to (R-005): the work tree the
                    // current directory is in, read through the gate's own runner —
                    // looked up on a refused command line too (#879), so the report
                    // of the refusal lands under the root of the repository the run
                    // started in. When git named no root — a refused command line
                    // outside a work tree, or a directory that is none — the run
                    // writes no default report (issue #835): a fully qualified
                    // `--output` is still written, with the directory the run
                    // started in as the boundary of the walk, and the last line of
                    // stdout says there is no SARIF. A run without a root carries a
                    // failure: the command line was refused, or the directory was —
                    // the command line's refusal wins.
                    string start = Directory.GetCurrentDirectory();
                    GitResult root = await GitRunner.RunAsync(start, _revParseTopLevel, allowFetch: false, deadline: null, cancellationToken).ConfigureAwait(false);
                    if (root.ExitCode is not 0)
                    {
                        failure ??= NoRepositoryProblem(root);
                        return CheckReportWriter.Writer.WriteForUnknownRoot(
                            DepsReports.Error(failure, settings: null), parseResult.GetValue(output), start);
                    }

                    string repositoryRoot = root.StandardOutput.Trim();
                    string outputPath = CheckReportWriter.Writer.ResolveOutputPath(parseResult.GetValue(output), repositoryRoot, "check.sarif");

                    // The failure of the command line or of the directory: the run
                    // read no settings of its own before it refused, so the report
                    // carries none — the settings section is absent, as it was.
                    return failure is not null
                        ? CheckReportWriter.Writer.WriteAndReport(DepsReports.Error(failure, settings: null), outputPath, repositoryRoot)
                        : await CheckAsync(
                            parseResult.GetValue(head) ?? "HEAD",
                            repositoryRoot, outputPath, time, mirror, host, cancellationToken).ConfigureAwait(false);
                };
            }
        }
    }

    // The run itself. Both modes read every project of the head (plan
    // ruling "Which projects SYV0022 reads"): a framework's end of
    // support is a property of the head, not of the change — and both
    // run the host comparison the same way (R-061). The run goes in
    // two steps, each its own method so the command stays within its
    // coupling ceiling (SYA0103): the head is read whole first, then
    // what it read is compared and reported.
    private static async Task<int> CheckAsync(
        string revision,
        string repositoryRoot,
        string outputPath,
        TimeProvider time,
        MirrorOptions mirror,
        HostOptions host,
        CancellationToken ct)
    {
        HeadCheck head = await ReadHeadAsync(revision, repositoryRoot, outputPath, ct).ConfigureAwait(false);
        if (head.Refused)
        {
            // The step's exit is set whenever it refused, and the
            // refusal's report is already written.
            return head.Exit.Value;
        }

        return EvaluateAndReport(head.Projects, head.Settings, repositoryRoot, outputPath, time, mirror, host);
    }

    // The first step: the head's commit is resolved and its tree
    // listed once, and the settings read and the projects walk share
    // the one listing. What the head read refused is SYV-TFM, exit 2;
    // a settings file with a problem is SY-SETTINGS, exit 2, like Git.
    // The refusals are reported here and answered as the step's exit;
    // what survives carries the projects and the settings on. A refusal
    // carries the deviations of the run when the run knew them (issue
    // #968): the head commit could not be read at all before the
    // settings were, so that refusal carries none, and the settings
    // file with a problem carries none either — there are no
    // deviations to show of a file that would not read.
    private static async Task<HeadCheck> ReadHeadAsync(
        string revision,
        string repositoryRoot,
        string outputPath,
        CancellationToken ct)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repositoryRoot, revision, ct).ConfigureAwait(false);
        if (read.HasProblem)
        {
            // The commit or the listing: the head was not read at all,
            // and the run fails closed on git's own words.
            return HeadCheck.Refusal(
                DepsRefusals.ReportProblems(GateErrors.Tfm, [read.Problem], outputPath, repositoryRoot));
        }

        DepsSettingsLoad settings = await DepsSettings.LoadHeadAsync(read.Head, ct).ConfigureAwait(false);
        if (settings.Problem is { } problem)
        {
            return HeadCheck.Refusal(
                DepsRefusals.ReportProblem(DepsSettings.ProblemId, problem.Message, outputPath, repositoryRoot));
        }

        HeadProjectsResult projects = await HeadProjects.ReadAsync(read.Head, settings.ExcludeProjects, ct)
            .ConfigureAwait(false);
        if (projects.HasProblems)
        {
            return HeadCheck.Refusal(
                DepsRefusals.ReportProblems(GateErrors.Tfm, projects.Problems, outputPath, repositoryRoot, settings.Settings?.Deviations));
        }

        return HeadCheck.Read(projects, settings);
    }

    // The second step: the declared frameworks ask the mirror for
    // their channels before the rules run — the platform's channels
    // whole or not at all (R-022), the frameworks' own channels
    // lenient about the one thing the plan allows: a TFM channel the
    // release index does not list is not checked (the mirror may be
    // older than the framework), not SYV-MIRROR — and the rules then
    // compare them on the same clock the host rules read — one
    // `Today`, one mirror, one report. A moniker outside the legal
    // grammar is answered first, as a problem of the head read
    // (review 1.4, item 3): SYV-TFM, exit 2, before the mirror or
    // the platform is asked anything — capped (review 1.4, item 6)
    // where it is built: at most 100 problems, then one closing
    // line that counts the rest, like the not-checked log, so a
    // hostile tree cannot swamp the refusal. A host refusal is
    // reported as the pipeline reports it; what survives is one
    // merged report. Both refusals carry the deviations of the run
    // (issue #968): the settings were read before them, so a reader
    // sees the settings the refusal happened under.
    private static int EvaluateAndReport(
        HeadProjectsResult projects,
        DepsSettingsLoad settings,
        string repositoryRoot,
        string outputPath,
        TimeProvider time,
        MirrorOptions mirror,
        HostOptions host)
    {
        // The settings are set whenever the run came this far; the
        // belt answers their null with the file-less defaults.
        GateSettings gateSettings = settings.Settings ?? GateSettings.Defaults(DepsSettings.Section);

        IReadOnlyList<TfmInput> inputs = TfmPlatform.InputsOf(projects.Projects);
        IReadOnlyList<string> monikerProblems = TfmRules.IllegalMonikerProblems(inputs);
        if (monikerProblems.Count > 0)
        {
            return DepsRefusals.ReportProblems(GateErrors.Tfm, monikerProblems, outputPath, repositoryRoot, gateSettings.Deviations);
        }

        HostRunResult run = HostRun.Evaluate(time, mirror, host, TfmRules.ChannelsOf(inputs));
        if (run.Refused)
        {
            return DepsRefusals.Report(run, outputPath, repositoryRoot, gateSettings.Deviations);
        }

        TfmVerdict frameworks = TfmRules.Evaluate(inputs, HostPlatform.Channels(run.Catalog), HostRun.Today(time));

        return CheckReportWriter.Writer.WriteAndReport(
            DepsReports.Check(run.Verdict, run.Platform, frameworks, projects.Excluded, projects.ExcludedWithheld, projects.Submodules, gateSettings.Deviations),
            outputPath, repositoryRoot);
    }

    private static ToolProblem? Validate(
        ParseResult parseResult,
        Option<bool> full,
        Option<bool> affected,
        Option<string?> baseRef,
        Option<string?> head)
    {
        if (parseResult.GetValue(full) == parseResult.GetValue(affected))
        {
            return new ToolProblem(GateErrors.Usage, "exactly one of --full or --affected is required");
        }

        return ValidateRef("--base", parseResult.GetValue(baseRef))
            ?? ValidateRef("--head", parseResult.GetValue(head) ?? "HEAD");
    }

    // A ref the command line names must be a ref: a value that is empty or
    // starts with a dash names none. It is a usage error, not a failure of
    // the run.
    private static ToolProblem? ValidateRef(string optionName, string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length > 0 && !value.StartsWith('-', StringComparison.Ordinal))
        {
            return null;
        }

        return new ToolProblem(GateErrors.Usage, $"{optionName} must name a ref; got '{value}'");
    }

    // The gate error of a directory that is not a work tree: what git said
    // on stderr. A git that could not be run at all (exit code -1, the
    // reason in StandardError) is named as its own message: the run never
    // asked git about the directory, so it owes no work-tree answer.
    private static ToolProblem NoRepositoryProblem(GitResult root)
    {
        if (root.ExitCode is -1)
        {
            return new ToolProblem(
                GateErrors.NoRepository,
                "git could not be run: " + root.StandardError.Trim());
        }

        return new ToolProblem(
            GateErrors.NoRepository,
            "not a git work tree: " + root.StandardError.Trim());
    }

    // The head read of one `check` run: the projects and the settings
    // the step read, or the exit of the refusal that ended it — the
    // refusal's report is already written when the step answers, so
    // the caller returns the exit and reads nothing else. Exactly one
    // half is ever set: only `Refused` and `Read` build one.
    private sealed record HeadCheck(int? Exit, HeadProjectsResult? Projects, DepsSettingsLoad? Settings)
    {
        // The refusal that ended the step, its report already written.
        public static HeadCheck Refusal(int exit) => new(exit, Projects: null, Settings: null);

        // The head that was read whole: its projects and its settings.
        public static HeadCheck Read(HeadProjectsResult projects, DepsSettingsLoad settings)
            => new(Exit: null, projects, settings);

        // The mark of a refusal; a head that was read carries both
        // halves and no exit.
        [MemberNotNullWhen(true, nameof(Exit))]
        [MemberNotNullWhen(false, nameof(Projects))]
        [MemberNotNullWhen(false, nameof(Settings))]
        public bool Refused => Exit is not null;
    }
}
