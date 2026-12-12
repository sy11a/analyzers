using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Cli;

// The jscpd install and run flow (spec R-040, R-041, R-044). The CheckCommand installs
// the pinned binary as the first thing after the solution evaluation: a download or hash
// failure aborts the run with `SY-JSCPD` before any rule pass runs (S-4). This helper
// runs the gate's two jscpd invocations on `--affected` (the main run with
// `--baseline-from-ref` and the advisory run with `--max-gap-lines`); on `--full` only
// the main run is done. Every run scans the same pinned list of the solution's compiled
// .cs files (`JscpdSources`, R-040, #287), computed once per check by the caller and
// passed in as `sources`.
//
// `RunAffectedAsync` calls `RunAdvisoryAsync` for its advisory half; `pack --diff` (case
// 0005 P4 R-004) calls `RunAdvisoryAsync` directly so it pays for one jscpd invocation
// (the advisory one) and never pays for the gate run it would never read.
//
// The temp directories the runners create live under `Path.GetTempPath()` so they are
// outside the repository and so a repository `git status` never sees them (decision 0006).
internal static class JscpdPass
{
    // The one jscpd invocation the gate makes for the run. Returns null on success, or an
    // error report (status Error, `SY-JSCPD` tool problem, no findings) on a failure.
    public static CheckReport JscpdToolFailureReport(string reason, string mode)
    {
        CheckReport report = BuildEmptyErrorReport(mode);
        return report with { Problems = [new ToolProblem("SY-JSCPD", reason)] };
    }

    // The full run: jscpd (no `--baseline-from-ref`) + collect Type 1/2 clones. The install
    // step ran already in the check command (the binary is ~50 MB, we don't want to install
    // twice per `check`). The full run is a single jscpd invocation, so it returns the same
    // `JscpdRunResult` shape as `RunAsync`.
    public static async Task<JscpdRunResult> RunFullAsync(string repositoryRoot, IReadOnlyList<string> sources, JscpdPlatform platform, string executablePath, CancellationToken cancellationToken)
    {
        string tempDir = CreateJscpdTempDir();
        try
        {
            // The jscpd run is the `clones` phase (#1368 C8, a stderr line only).
            return await PhaseTiming.TimeAsync(
                "clones",
                async () => await JscpdRunner.RunAsync(platform, executablePath, repositoryRoot, tempDir, sources, Array.Empty<string>(), cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        }
        finally
        {
            JscpdRunner.DeleteTempDir(tempDir);
        }
    }

    // The advisory run (with `--max-gap-lines`): the Type 3 clone list
    // `ClonePass.EmitAdvisory` returns over the same sources the gate scans, filtered to
    // clones that touch a changed line. The install step ran already in the check
    // command. Called once from each of two places: from `RunAffectedAsync` (as the
    // advisory half) and from `pack --diff` (as the only run, P4 R-004).
    public static async Task<JscpdAdvisoryResult> RunAdvisoryAsync(
        string repositoryRoot,
        IReadOnlyList<string> sources,
        string baseRef,
        ChangedLines changedLines,
        JscpdPlatform platform,
        string executablePath,
        CancellationToken cancellationToken)
    {
        List<string> advisoryFlags =
        [
            "--baseline-from-ref",
            baseRef,
            "--max-gap-lines",
            JscpdPolicy.AdvisoryMaxGapLines.ToString(CultureInfo.InvariantCulture),
        ];

        string tempDir = CreateJscpdTempDir();
        try
        {
            JscpdRunResult advisoryResult = await JscpdRunner.RunAsync(platform, executablePath, repositoryRoot, tempDir, sources, advisoryFlags, cancellationToken).ConfigureAwait(false);
            if (!advisoryResult.Succeeded)
            {
                return JscpdAdvisoryResult.Fail(advisoryResult.FailureMessage ?? "jscpd advisory run failed");
            }

            IReadOnlyList<CloneRow> advisory = ClonePass.EmitAdvisory(advisoryResult.Report!, changedLines, repositoryRoot);
            return JscpdAdvisoryResult.Ok(advisory);
        }
        finally
        {
            JscpdRunner.DeleteTempDir(tempDir);
        }
    }

    // The affected main run (with `--baseline-from-ref`) plus the advisory run (with
    // `--max-gap-lines`). Returns the main JSON, the gate's SYA1201 findings, and the
    // Type 3 advisory list (the gate consumes both findings and clones; no caller reads
    // the advisory JSON, so `RunAdvisoryAsync` returns only what it needs). The install
    // step ran already in the check command. The advisory half is delegated to
    // `RunAdvisoryAsync` so the gate and the review-pack caller share one body.
    public static async Task<JscpdAffectedResult> RunAffectedAsync(string repositoryRoot, IReadOnlyList<string> sources, string baseRef, ChangedLines changedLines, JscpdPlatform platform, string executablePath, CancellationToken cancellationToken)
    {
        List<string> mainFlags =
        [
            "--baseline-from-ref",
            baseRef,
        ];

        string mainTempDir = CreateJscpdTempDir();
        try
        {
            // The jscpd run is the `clones` phase (#1368 C8, a stderr line only).
            JscpdRunResult mainResult = await PhaseTiming.TimeAsync(
                "clones",
                async () => await JscpdRunner.RunAsync(platform, executablePath, repositoryRoot, mainTempDir, sources, mainFlags, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            if (!mainResult.Succeeded)
            {
                return JscpdAffectedResult.Fail(mainResult.FailureMessage ?? "jscpd failed");
            }

            JscpdAdvisoryResult advisory = await RunAdvisoryAsync(repositoryRoot, sources, baseRef, changedLines, platform, executablePath, cancellationToken).ConfigureAwait(false);
            if (!advisory.Succeeded)
            {
                return JscpdAffectedResult.Fail(advisory.FailureMessage);
            }

            IReadOnlyList<Finding> sya1201 = ClonePass.EmitFindings(mainResult.Report!, changedLines, repositoryRoot, cancellationToken);
            return JscpdAffectedResult.Ok(mainResult.Report!, sya1201, advisory.AdvisoryClones);
        }
        finally
        {
            JscpdRunner.DeleteTempDir(mainTempDir);
        }
    }

    // The temp dir lives outside the repository (the brief): under `Path.GetTempPath()`,
    // not under the consumer repo. Each run gets its own GUID so two concurrent runs
    // never collide. The directory itself is created by `JscpdRunner.TryPrepareTemp`,
    // which also reports the failure when the create fails.
    private static string CreateJscpdTempDir()
        => Path.Combine(Path.GetTempPath(), "sy11a-arch-jscpd-" + Guid.NewGuid().ToString("N"));

    private static CheckReport BuildEmptyErrorReport(string mode)
    {
        CheckRunInfo run = new(
            mode,
            BaseRef: null,
            BaseSha: null,
            ChangedFiles: null,
            FullReason: null,
            SelectedProjects: null,
            BuildSeconds: null);
        return new CheckReport(
            CheckStatus.Error,
            CheckExitCodes.ToolFailure,
            Array.Empty<RuleInfo>(),
            Array.Empty<Finding>(),
            Array.Empty<ToolProblem>(),
            Array.Empty<string>(),
            run);
    }
}

