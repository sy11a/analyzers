using System.Diagnostics;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// The one retry today's rules allow around a build attempt, split out of
// CheckPipeline (SYA0103 coupling ceiling): which failures are retried
// (ShouldRetry, AnyEvidenceProblem), and the guard that every returned
// report - the first or the retry's - passes through
// BuildRequest.WithSelectionTrust (#601).
internal static class BuildRetry
{
    // The attempt, and the one retry the rules allow (ShouldRetry). Decision
    // 0009: no second restore - the restore result is unchanged by the failed
    // build, so the retry reuses the packages the first restore wrote (at the
    // run's effective packages root: the real root when it lies outside $HOME,
    // the .nuget throwaway the restore wrote into - still mounted for the
    // build - when it does not, #962). #601: whichever report is returned, the
    // first or the retry's, goes through WithSelectionTrust once, here, so a
    // selection that changed or an imported targets file that appeared during
    // either attempt is refused and reported, never returned clean.
    //
    // This overload builds the attempt, times the build and tags the report;
    // the retry flow itself is the rows' overload below - the one copy of it.
    internal static async Task<(CheckReport Report, CheckPipeline.BuildOutcome Outcome)> RunAsync(
        BuildRequest request,
        string buildDir,
        BuildSandbox? sandbox,
        InjectPolicy? inject,
        CancellationToken cancellationToken)
    {
        Stopwatch buildStopwatch = Stopwatch.StartNew();
        (CheckReport Report, CheckPipeline.BuildOutcome Outcome) last = await RunAsync(
            request,
            async () =>
            {
                // The attempt itself: the build, the expected-projects check and the
                // report. Per M4 fix 10 finding 1: the expected-projects check must
                // run on every build result, not only the first. The first build may
                // have hit a transient failure (an empty build dir, no logger
                // record); the retry must apply the same check or a still-missing
                // project sails through as SY-CLEAN on its second chance.
                // #1368 C8: the build and the analysis of its evidence are each a
                // `phase:` line on stderr (report only); the analysis includes the
                // signature verifies, which write their own `verify` line.
                CheckPipeline.BuildOutcome outcome = await PhaseTiming.TimeAsync(
                    "build",
                    async () => await CheckPipeline.RunBuildOnceAsync(request, buildDir, sandbox, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
                CheckPipeline.ApplyExpectedProjectsCheck(outcome, request.ExpectedProjectsForFull);
                CheckReport report = await PhaseTiming.TimeAsync(
                    "analysis",
                    async () => await CheckPipeline.FinalizeReportAsync(outcome, request, buildDir, inject, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
                return (report, outcome);
            },
            () =>
            {
                BuildSandboxStage.ResetRunDirectory(buildDir);

                // #1396: the retry reuses the build plan, and the first build ran
                // repository code; the working directory's refusals run again,
                // over that plan, before the second sandbox binds and enters it.
                if (sandbox is null)
                {
                    return;
                }

                BuildSandboxPlan.RecheckBuildWorkingDirectory(request, buildDir, sandbox);
            }).ConfigureAwait(false);
        buildStopwatch.Stop();
        return (CheckPipeline.TagReportTiming(last.Report, last.Outcome, buildStopwatch, request.RepositoryRoot), last.Outcome);
    }

    // The one retry flow, with the attempt and the reset handed in (the rows
    // run it without a build); the reset reports a failure as a
    // BuildSandboxException (#1374), and so does the working directory's
    // recheck that runs with it (#1396). The decision, the reason, the reset and the
    // second attempt are one code each (ShouldRetry, FormatRetryReason,
    // WithSelectionTrust).
    internal static async Task<(CheckReport Report, CheckPipeline.BuildOutcome Outcome)> RunAsync(
        BuildRequest request,
        Func<Task<(CheckReport Report, CheckPipeline.BuildOutcome Outcome)>> attempt,
        Action resetBuildDirectory)
    {
        (CheckReport Report, CheckPipeline.BuildOutcome Outcome) first = await attempt().ConfigureAwait(false);

        if (!ShouldRetry(request, first.Report, first.Outcome))
        {
            return (request.WithSelectionTrust(first.Report), first.Outcome);
        }

        string reason = FormatRetryReason(first.Report.Problems);
        await Console.Error.WriteLineAsync($"retrying after: {reason}", CancellationToken.None).ConfigureAwait(false);

        // #1374: a reset that fails is SY-SANDBOX on the first report, exit 2,
        // and no retry - the retry would build on whatever the reset left.
        try
        {
            resetBuildDirectory();
        }
        catch (BuildSandboxException ex)
        {
            CheckReport failed = first.Report with
            {
                Status = CheckStatus.Error,
                ExitCode = CheckExitCodes.ToolFailure,
                Problems = [.. first.Report.Problems, new ToolProblem("SY-SANDBOX", ex.Message)],
            };
            return (request.WithSelectionTrust(failed), first.Outcome);
        }

        (CheckReport Report, CheckPipeline.BuildOutcome Outcome) second = await attempt().ConfigureAwait(false);
        return (request.WithSelectionTrust(second.Report), second.Outcome);
    }

    // Per M7 (T74): the no-retry decision needs every evidence-class problem.
    // SY-BUILDLOG (a rejected logger record) lives in the build outcome
    // (`first.Problems`); SY-EVIDENCE (a SARIF/logger disagreement) is added
    // by ReportBuilder on top of the build's problems, so it is only in
    // `firstReport.Problems`. Both rule out a retry: a second build would
    // produce the same logger record and the same disagreement, and the
    // SARIF would still be rewritten / the record would still be rejected.
    //
    // 0006 step 2 round msbuild: an msbuild build's evidence comes from the
    // binlog replay, which reports its failures as SY-BUILDLOG. Re-running
    // msbuild would fail the replay the same way; the AnyEvidenceProblem
    // check covers it.
    //
    // #601: a selection that changed (SY-TRUST, SelectionTrustProblem) is
    // not retried either: the retry would hit the same guard.
    internal static bool ShouldRetry(BuildRequest request, CheckReport report, CheckPipeline.BuildOutcome outcome)
    {
        return report.ExitCode is 2
            && !AnyEvidenceProblem(outcome.Problems)
            && !AnyEvidenceProblem(report.Problems)
            && request.TrackedFiles.GitProblem is null
            && request.SelectionTrustProblem() is null;
    }

    private static string FormatRetryReason(IReadOnlyList<ToolProblem> problems)
    {
        return problems.Count > 0
            ? $"{problems[0].Id}: {problems[0].Message}"
            : "unknown";
    }

    // Per M4 fix 19 item 2 + M7 (T72): a rejected evidence record (SY-BUILDLOG) and
    // an evidence/SARIF disagreement (SY-EVIDENCE) all mean the build cannot be
    // re-tried to recover - the same record is just as likely to be produced again.
    // Retry would only repeat the same failure mode; the SARIF/logger split would still
    // disagree, the reader would still reject the same malformed record. A pure
    // SY-NOTBUILT (e.g. a build that did not record any project for a path) still retries,
    // because the build extension may have been loaded this time.
    //
    // Decision 0009 "Failure": SY-SANDBOX (the sandboxed build failed on a missing
    // read-only root) joins them - the sandbox plan is deterministic, so the retry
    // would hit the same root; the gate never retries it. A runtime bwrap failure
    // (`bwrap: ...` first line, e.g. `open /proc/N/ns/ns failed`, possibly
    // transient) is SY-SANDBOX too and is not retried on purpose (#590): the
    // gate fails closed rather than guess whether the sandbox failure was
    // transient.
    private static bool AnyEvidenceProblem(IReadOnlyList<ToolProblem> problems)
    {
        foreach (ToolProblem problem in problems)
        {
            if (problem.Id is BuildEvidenceReader.ProblemId or Sy11a.Lint.Report.EvidenceCrossCheck.EvidenceProblemId or "SY-SANDBOX")
            {
                return true;
            }
        }

        return false;
    }
}
