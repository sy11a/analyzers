using System.Reflection;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The report-writing tail of `check`: every path that ends in a
// `CheckReport` - the final report, the SY-GRAPH / SY-GIT failure
// reports, the Nothing-affected report, the SY-BUILD restore / build
// failure - handed, with the tool it names, to the shared report flow.
// It lives apart from `CheckCommand`, which would otherwise be over the
// SYA0103 coupling limit (0003 R-050).
//
// The flow itself — the path of the report file, the write of the SARIF
// file and of the Markdown, and the exit code of the write — lives in
// Sy11a.Gate's GateReportWriter (#915); what is here is the report each
// failure and each run assembles, and the tool Test writes as:
// `sy11a-test`, the version of Test's own assembly, stdout and stderr.
//
// Test's writer is the shared writer itself, bound to Test's tool. A
// caller names `CheckReportWriter` and never the shared type: the
// coupling of the caller does not grow with the fold (SYA0103, 0003
// R-050).
internal sealed class CheckReportWriter : GateReportWriter
{
    // The name of the tool in the SARIF run and in the Markdown header.
    public const string ToolName = "sy11a-test";

    // The exit code of a cancelled run whose report landed: the SIGTERM
    // code (128 + 15), the code mutate answers a SIGTERM with.
    private const int CancelledExitCode = 143;

    // The writer of Test's reports: the shared flow, bound to Test's tool.
    public static readonly CheckReportWriter Writer = new(ToolName, typeof(CheckReportWriter).Assembly);

    private CheckReportWriter(string toolName, Assembly assembly)
        : base(toolName, assembly)
    {
    }

    // Surfaces a failed build or restore as an SY-BUILD tool problem and writes the
    // pre-run report. SY-BUILD covers both restore and MSBuild failures per
    // docs/reference/check-report.md. The runner already produced the output tail;
    // this method only formats and returns the exit code.
    // `reportSections` is the Markdown the tool appends after the report (the
    // policy-only line of #1126 among it): empty for the callers that have no
    // section to add.
    public static int ReportProcessFailure(
        string phase,
        string mode,
        ChangeSet? changeSet,
        string? fullReason,
        IReadOnlyList<RunProject> selectedRunProjects,
        IReadOnlyList<Finding> findings,
        List<ToolProblem> problems,
        BuildResult failed,
        double? buildSeconds,
        string outputFullPath,
        string repositoryRoot,
        string reportSections = "")
    {
        string exitCode = failed.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        problems.Add(new ToolProblem(
            "SY-BUILD",
            $"the {phase} failed (exit {exitCode}). Output tail:{Environment.NewLine}{OutputTail.Tail(failed.Output, 20)}"));
        return WriteFinalReport(mode, changeSet, fullReason, selectedRunProjects,
            findings, problems, nothingAffected: false, buildSeconds,
            outputFullPath, repositoryRoot, reportSections);
    }

    // Findings have two levels: `error` fails the gate (exit 1), `note` is report
    // only and leaves the run clean (exit 0), R-087. `reportSections` is the
    // Markdown the tool appends after MarkdownReport.Render for the happy
    // path: the pyramid (R-085) and the slowest tests (R-087). Early-exit
    // callers leave it empty (default), so nothing changes for them.
    // `otherConfigurations` is the deduplicated, repo-relative list of every
    // non-outer build context the records captured (plan 0001
    // buildlog-configuration): the report lists it; it never fails the gate.
    // `sections` are the optional lists of the shared report (the rules the
    // run did not check, with the reason why): null when the run checked
    // every rule, so the report carries none of them.
    public static int WriteFinalReport(
        string mode,
        ChangeSet? changeSet,
        string? fullReason,
        IReadOnlyList<RunProject> selectedRunProjects,
        IReadOnlyList<Finding> findings,
        IReadOnlyList<ToolProblem> problems,
        bool nothingAffected,
        double? buildSeconds,
        string outputFullPath,
        string repositoryRoot,
        string reportSections = "",
        IReadOnlyList<RunOtherConfiguration>? otherConfigurations = null,
        CheckReportSections? sections = null)
    {
        CheckReport report = FinalReport(
            mode, changeSet, fullReason, selectedRunProjects, findings, problems,
            nothingAffected, buildSeconds, otherConfigurations, sections);
        return Writer.WriteAndReport(report, outputFullPath, repositoryRoot, reportSections);
    }

    // The report of a run that was cancelled (a SIGTERM during the run):
    // the final report, with the problems the run collected (the run's own
    // SYT-TIMEOUT names the cancellation), and the exit code 143, the
    // SIGTERM code of mutate. No "internal error" reaches stderr: the
    // cancellation is the run's answer, not a crash of the tool.
    //
    // A report that did not land is a tool failure (2), the way mutate's
    // interrupted write answers a write that did not go through: the
    // SIGTERM code says "the run was stopped", the tool failure says "and
    // the report is missing".
    //
    // The exit code of the write cannot be the signal: the report of a
    // cancelled run is an error report, so its code is the tool failure
    // (2) — the very code a refused write answers with. A file on disk
    // cannot be the signal either: a report of an earlier run at the same
    // path would make a refused write look landed. The write says itself
    // whether the SARIF landed.
    public static int WriteCancelledReport(
        string mode,
        ChangeSet? changeSet,
        string? fullReason,
        IReadOnlyList<RunProject> selectedRunProjects,
        IReadOnlyList<Finding> findings,
        IReadOnlyList<ToolProblem> problems,
        double? buildSeconds,
        string outputFullPath,
        string repositoryRoot,
        string reportSections = "",
        IReadOnlyList<RunOtherConfiguration>? otherConfigurations = null,
        CheckReportSections? sections = null)
    {
        CheckReport report = FinalReport(
            mode, changeSet, fullReason, selectedRunProjects, findings, problems,
            nothingAffected: false, buildSeconds, otherConfigurations, sections);
        ReportWriteResult written = Writer.Write(report, outputFullPath, repositoryRoot, reportSections);
        return written.Landed && written.ExitCode is CheckExitCodes.ToolFailure ? CancelledExitCode : CheckExitCodes.ToolFailure;
    }

    // The final report of the run, built and not yet written: the status
    // and the exit code follow from the problems, the findings and the
    // nothing-affected flag.
    private static CheckReport FinalReport(
        string mode,
        ChangeSet? changeSet,
        string? fullReason,
        IReadOnlyList<RunProject> selectedRunProjects,
        IReadOnlyList<Finding> findings,
        IReadOnlyList<ToolProblem> problems,
        bool nothingAffected,
        double? buildSeconds,
        IReadOnlyList<RunOtherConfiguration>? otherConfigurations = null,
        CheckReportSections? sections = null)
    {
        bool hasErrors = findings.Any(f => !string.Equals(f.Level, "note", StringComparison.Ordinal));
        CheckStatus status = (problems.Count > 0, nothingAffected, hasErrors) switch
        {
            (true, _, _) => CheckStatus.Error,
            (_, true, _) => CheckStatus.NothingAffected,
            (_, _, true) => CheckStatus.Findings,
            _ => CheckStatus.Clean,
        };

        return new CheckReport(
            status,
            CheckExitCodes.For(status),
            TestRules.For(findings.Select(f => f.RuleId)),
            findings,
            problems,
            Array.Empty<string>(),
            new CheckRunInfo(
                mode,
                changeSet?.BaseRef,
                changeSet?.BaseSha,
                changeSet?.ChangedFiles,
                fullReason,
                selectedRunProjects,
                buildSeconds,
                otherConfigurations),
            sections);
    }

    // The report of a run the gate's sandbox refused before its tests
    // (#1369 S4-1b): the restore sandbox's refusal (TestRestoreOutcome) or
    // the run's temp root the gate refused, as one SYT-PREFLIGHT problem
    // (exit 2), with the change set and the R-073 findings the run had.
    public static int WritePreflightFailureReport(string message, string mode, ChangeSet? changeSet, IReadOnlyList<Finding> findings, string outputFullPath, string repositoryRoot) =>
        WriteFinalReport(mode, changeSet, fullReason: null, selectedRunProjects: [], findings, [new ToolProblem("SYT-PREFLIGHT", message)], nothingAffected: false, buildSeconds: null, outputFullPath, repositoryRoot);

    // A restore that did not pass (TestRestore): the sandbox's refusal is
    // SYT-PREFLIGHT, a restore that ran and failed SY-BUILD.
    public static int ReportRestoreFailure(TestRestoreOutcome outcome, string mode, ChangeSet? changeSet, IReadOnlyList<Finding> findings, string outputFullPath, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.SandboxRefusal is { } refusal
            ? WritePreflightFailureReport(refusal, mode, changeSet, findings, outputFullPath, repositoryRoot)
            : ReportProcessFailure("restore", mode, changeSet, fullReason: null, selectedRunProjects: [], findings, problems: [], outcome.Failed!, buildSeconds: null, outputFullPath, repositoryRoot);
    }

    // A graph read that failed (SY-GRAPH) or that the build sandbox refused
    // to run (#1369 S4-2b, TestGraphRead: SYT-PREFLIGHT): the problem
    // carries the failure's own id, so a refusal is never reported as
    // SY-GRAPH. Both are exit 2.
    public static int WriteGraphFailureReport(AffectedException ex, string mode, ChangeSet? changeSet, string outputFullPath, string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(ex);
        CheckReport report = new(
            CheckStatus.Error,
            CheckExitCodes.ToolFailure,
            Array.Empty<RuleInfo>(),
            Array.Empty<Finding>(),
            [new ToolProblem(ex.RuleId, ex.Message)],
            Array.Empty<string>(),
            new CheckRunInfo(
                mode,
                changeSet?.BaseRef,
                changeSet?.BaseSha,
                changeSet?.ChangedFiles,
                FullReason: null,
                SelectedProjects: null,
                BuildSeconds: null));
        return Writer.WriteAndReport(report, outputFullPath, repositoryRoot);
    }

    // Surfaces a failed git read or test-change diff as a `SY-GIT` tool
    // problem and writes the affected-mode pre-run report (R-080, R-073).
    // The change set is known only for a test-change failure (the git
    // read succeeded before the test-change diff); for a git failure
    // it was never produced. The report's `CheckRunInfo` leaves the
    // change set out on these failure paths (the R-080 / R-073 report
    // shape does not record it). The label `SY-GIT` covers both.
    public static int WriteGitFailureReport(AffectedException ex, string outputFullPath, string repositoryRoot)
    {
        CheckReport report = new(
            CheckStatus.Error,
            CheckExitCodes.ToolFailure,
            Array.Empty<RuleInfo>(),
            Array.Empty<Finding>(),
            [new ToolProblem(ex.ProblemIdOr("SY-GIT"), ex.Message)],
            Array.Empty<string>(),
            new CheckRunInfo(
                "affected",
                BaseRef: null,
                BaseSha: null,
                ChangedFiles: null,
                FullReason: null,
                SelectedProjects: null,
                BuildSeconds: null));
        return Writer.WriteAndReport(report, outputFullPath, repositoryRoot);
    }

    public static int WriteNothingAffectedReport(
        ChangeSet changeSet,
        IReadOnlyList<Finding> findings,
        string outputFullPath,
        string repositoryRoot)
    {
        CheckReport report = new(
            CheckStatus.NothingAffected,
            CheckExitCodes.For(CheckStatus.NothingAffected),
            TestRules.For(findings.Select(f => f.RuleId)),
            findings,
            Array.Empty<ToolProblem>(),
            Array.Empty<string>(),
            new CheckRunInfo(
                "affected",
                changeSet.BaseRef,
                changeSet.BaseSha,
                changeSet.ChangedFiles,
                FullReason: null,
                SelectedProjects: null,
                BuildSeconds: null));
        return Writer.WriteAndReport(report, outputFullPath, repositoryRoot);
    }
}
