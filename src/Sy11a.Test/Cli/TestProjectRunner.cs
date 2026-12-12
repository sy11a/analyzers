using System.Diagnostics;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// One project of the plan: the reset of its results directory and its run —
// the first run as planned, then the single flaky retry (R-075) when the
// first run qualifies, then the outcome mapping. The project's findings and
// tool problems are its own (the run is parallel, so a project never writes
// into the shared lists), and the run it made rides along in the outcome.
//
// A first run whose TRX the link-safe read refused (#884) stops the project
// here: one SYT-RUN, no retry, no mapping. A SYT-RUN tool problem on one
// project is recorded and the remaining projects still run; the caller
// reports everything at the end.
internal static class TestProjectRunner
{
    // One project's run: the first run as planned, then the single flaky
    // retry (R-075) when the first run qualifies, then the outcome mapping.
    // A first run whose TRX the link-safe read refused (#884) stops the
    // project here: one SYT-RUN, no retry, no mapping. The first run's wall
    // time and its TRX results (or an empty list when the TRX could not be
    // read) go into the run, so the report-only sections (the project runs,
    // the pyramid and the slowest tests) can be built without re-parsing the
    // TRX. The Stopwatch wraps TestProcessRunner.RunAsync so the
    // measurement is the test process's own wall time, including the sandbox
    // and MTP startup; the retry's wall time is never measured (R-074 bounds
    // the whole project run, not one test).
    internal static async Task<ProjectRun> RunProjectAsync(
        TestRunPlanItem item,
        TestRunContext context,
        List<Finding> findings,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        TestProject project = item.Project;
        TestRunRequest request = new(
            context.DotnetPath,
            project.TargetPath,
            item.ResultsDirectory,
            context.RepositoryRoot,
            project.Name,
            project.Tier,
            project.Name + ".trx",
            [],
            RunDirectory: context.RunRoot);
        Stopwatch stopwatch = Stopwatch.StartNew();
        TestRunResult run = await TestProcessRunner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        TimeSpan firstRunDuration = stopwatch.Elapsed;
        (IReadOnlyList<TrxTestResult>? trxResults, string? trxRefusal) = TryReadTrx(
            Path.Combine(item.ResultsDirectory, request.TrxFileName), context.RepositoryRoot, run.ExitCode, [0, 2]);
        if (trxRefusal is { } refusal)
        {
            // #884: the results directory is the sandbox's one writable
            // bind, so a TRX the link-safe read refused — a symlink, a
            // FIFO, an unbounded file — is a run problem of this project,
            // and the project's run stops here: no retry is planned off a
            // directory the read refused, no outcome is mapped out of it
            // (a refusal is SYT-RUN, never a SYT-FAIL of the untrusted
            // tail), and the remaining projects still run.
            problems.Add(new ToolProblem("SYT-RUN", $"could not read the TRX of {project.Name}: {refusal}"));
            return new ProjectRun(item.ResultsDirectory, project.RepoRelativePath, project.Tier.Tier, firstRunDuration, []);
        }

        (TestRunResult? retryRun, IReadOnlyList<TrxTestResult>? retryTrxResults) =
            await RunRetryAsync(request, run, trxResults, context, problems, cancellationToken).ConfigureAwait(false);

        List<ToolProblem> runProblems = [];
        TestRunOutcomeMapper.Map(project, run, trxResults, retryRun, retryTrxResults, context.TouchedTestKeys, findings, runProblems);
        problems.AddRange(runProblems);
        return new ProjectRun(item.ResultsDirectory, project.RepoRelativePath, project.Tier.Tier, firstRunDuration, trxResults ?? []);
    }

    // The flaky retry (R-075): planned by TestRetryPlanner, run in
    // <results>/retry, whose reset happens after the first run and right before
    // the retry, so a file the first run left there can never be read as the
    // retry's TRX. Both results are null when there is no retry (no plan, an
    // escaped directory, or a failed reset); the first run's failures then stay
    // SYT-FAIL and nothing is reported for the retry itself. The escaped
    // directory is a tool problem, as for the first run, and so is a retry TRX
    // the link-safe read refused (#884): the reset failure and the missing plan
    // stay silent.
    private static async Task<(TestRunResult? RetryRun, IReadOnlyList<TrxTestResult>? TrxResults)> RunRetryAsync(
        TestRunRequest firstRun,
        TestRunResult firstResult,
        IReadOnlyList<TrxTestResult>? firstTrx,
        TestRunContext context,
        List<ToolProblem> problems,
        CancellationToken cancellationToken)
    {
        TestRunRequest? retryRequest = TestRetryPlanner.CreateRetry(firstRun, firstResult, firstTrx);
        if (retryRequest is null)
        {
            return (null, null);
        }

        string retryDirectory = retryRequest.ResultsDirectory;
        if (!PathHelper.IsUnder(retryDirectory, context.RunRoot))
        {
            problems.Add(new ToolProblem(
                "SYT-RUN",
                $"retry results directory for {retryRequest.ProjectName} is not under artifacts/sy11a-test/run; the retry is skipped"));
            return (null, null);
        }

        string? retryResetProblem = TestRunDirectory.TryReset(retryDirectory, context.RepositoryRoot);
        if (retryResetProblem is not null)
        {
            return (null, null);
        }

        TestRunResult retryRun = await TestProcessRunner.RunAsync(retryRequest, cancellationToken).ConfigureAwait(false);
        (IReadOnlyList<TrxTestResult>? retryTrxResults, string? retryRefusal) = TryReadTrx(
            Path.Combine(retryDirectory, retryRequest.TrxFileName), context.RepositoryRoot, retryRun.ExitCode, [0, 2]);
        if (retryRefusal is { } refusal)
        {
            // The one retry problem there is (#884): a retry TRX the
            // link-safe read refused is a run problem of the project, the
            // same SYT-RUN the first run's refusal is. The mapping still
            // runs on the first run's safely read TRX; the unread retry
            // just reads as "no TRX", so a failed test stays SYT-FAIL
            // instead of turning SYT-FLAKY over a directory the read
            // refused.
            problems.Add(
                new ToolProblem("SYT-RUN", $"could not read the retry TRX of {retryRequest.ProjectName}: {refusal}"));
            return (retryRun, null);
        }

        return (retryRun, retryTrxResults);
    }

    // Reads a run's TRX when the exit code is allowed and the file is
    // there; otherwise, or when it cannot be parsed, returns null ("no
    // TRX"). The read itself is link-safe (#884): RunResultFile walks the
    // way for links, refuses anything that is not a regular file — the
    // results directory is the sandbox's one writable bind — and bounds
    // the read at the TRX cap; a refusal comes back as the second member
    // and is the caller's SYT-RUN, not a silent "no TRX". The first run
    // is read on exit 0 (for the report sections only; null there just
    // gives an empty list) and on exit 2 (where null makes the mapper
    // fall back to the project-level SYT-FAIL). The retry is read on exit
    // 0 or 2 to see which failed tests passed.
    internal static (IReadOnlyList<TrxTestResult>? Results, string? Refusal) TryReadTrx(
        string trxPath, string repositoryRoot, int exitCode, ReadOnlySpan<int> allowedExitCodes)
    {
        if (!allowedExitCodes.Contains(exitCode))
        {
            return (null, null);
        }

        RunResultRead read = RunResultFile.TryRead(trxPath, repositoryRoot, RunResultFile.MaxTrxFileBytes);
        if (read.Text is not { } trxText)
        {
            // A refusal is the second member; a missing file stays null/null.
            return (null, read.Refusal);
        }

        try
        {
            return (TrxParser.ParseText(trxText), null);
        }
        catch (System.Xml.XmlException)
        {
            return (null, null);
        }
    }
}
