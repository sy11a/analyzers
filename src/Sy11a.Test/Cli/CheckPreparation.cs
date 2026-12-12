using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// The preparation of a `check` run before its selection, and the reports of
// its failures: the full mode's graph target, its sandboxed restore and its
// graph read (PrepareFullAsync), and the mapping of a failed affected-mode
// preparation (CommonSteps.PrepareAffectedContextAsync) to its report
// (WriteFailureReport). It lives apart from CheckCommand, which keeps the
// orchestration and would otherwise be over the SYA0103 coupling limit
// (0003 R-050, #1369 S4-1b).
internal static class CheckPreparation
{
    // The full mode's graph target and graph, or the exit code of the report
    // a failure wrote (EarlyExit; the other two are null then): a target that
    // does not resolve or a graph read that failed twice is SY-GRAPH, a
    // failed restore SY-BUILD, the restore sandbox's refusal and the graph
    // read's (#1369 S4-2b) SYT-PREFLIGHT, all exit 2 with no change set.
    public static async Task<(string? GraphTarget, ProjectGraph? Graph, int? EarlyExit)> PrepareFullAsync(
        string targetFullPath,
        string tempRoot,
        string targetsPath,
        string outputFullPath,
        string repositoryRoot,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        string graphTarget;
        try
        {
            graphTarget = CommonSteps.ResolveGraphTarget(targetFullPath);
        }
        catch (AffectedException ex)
        {
            return (null, null, CheckReportWriter.WriteGraphFailureReport(ex, "full", changeSet: null, outputFullPath, repositoryRoot));
        }

        // Restore before the graph read (#204): the test facts only exist after restore,
        // so an unrestored repo reads an empty graph and exits clean - a gate bypass. The
        // graph read then writes the *.ref.txt graph and the *.test.txt facts into the
        // graph dir; --full takes its test projects from the facts alone.
        // The restore runs in the run's restore sandbox (#1369 S4-1b): its
        // refusal is SYT-PREFLIGHT, a failed restore SY-BUILD, both exit 2.
        if (await TestRestore.RunAsync(graphTarget, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false) is { } restoreFailed)
        {
            return (null, null, CheckReportWriter.ReportRestoreFailure(restoreFailed, "full", changeSet: null, findings: [], outputFullPath, repositoryRoot));
        }

        (ProjectGraph? graph, AffectedException? graphFailure) = await CommonSteps.TryLoadGraphAsync(
            graphTarget, tempRoot, targetsPath, buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        return graph is null
            ? (null, null, CheckReportWriter.WriteGraphFailureReport(graphFailure!, "full", changeSet: null, outputFullPath, repositoryRoot))
            : (graphTarget, graph, null);
    }

    // Maps an `AffectedContextFailure` to the same report writer and
    // exit code (R-080, R-073): the targets-file check has no change
    // set, so the labelled stderr line is the whole outcome (exit 2,
    // no SARIF). The graph-resolve failure has no change set either,
    // but it carries the `AffectedException`, so `check` writes the
    // SY-GRAPH SARIF with a null change set, the same way master
    // handles the resolve failure (`#219`). The git, test-changes and
    // graph failures share the `SY-GIT` / `SY-GRAPH` tool problem
    // labels and write a SARIF; the restore failure writes a SARIF
    // with the `SY-BUILD` problem and the R-073 findings, and the restore
    // sandbox's refusal (#1369 S4-1b) one with the `SYT-PREFLIGHT` problem,
    // the change set and the R-073 findings (exit 2).
    public static int WriteFailureReport(
        AffectedContextFailure failure,
        string outputFullPath,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure.Kind switch
        {
            // The shared helper already wrote the labelled stderr
            // line; no change set, no findings, no report.
            AffectedContextFailureKind.TargetsFile => 2,

            AffectedContextFailureKind.GraphResolve => CheckReportWriter.WriteGraphFailureReport(failure.Exception!, "affected", changeSet: null, outputFullPath, repositoryRoot),

            AffectedContextFailureKind.Git => CheckReportWriter.WriteGitFailureReport(failure.Exception!, outputFullPath, repositoryRoot),
            AffectedContextFailureKind.TestChanges => CheckReportWriter.WriteGitFailureReport(failure.Exception!, outputFullPath, repositoryRoot),

            AffectedContextFailureKind.Restore => CheckReportWriter.ReportProcessFailure(
                "restore", "affected", failure.ChangeSet, fullReason: null, selectedRunProjects: [],
                failure.TestChangeFindings ?? [],
                problems: [],
                failed: failure.RestoreResult!, buildSeconds: null,
                outputFullPath, repositoryRoot),

            AffectedContextFailureKind.Graph => CheckReportWriter.WriteGraphFailureReport(failure.Exception!, "affected", failure.ChangeSet, outputFullPath, repositoryRoot),

            AffectedContextFailureKind.Sandbox => CheckReportWriter.WritePreflightFailureReport(
                failure.SandboxRefusal!, "affected", failure.ChangeSet, failure.TestChangeFindings ?? [], outputFullPath, repositoryRoot),

            _ => throw new InvalidOperationException(
                $"unhandled AffectedContextFailureKind: {failure.Kind}"),
        };
    }
}
