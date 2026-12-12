using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The restore of a sy11a-test run (#1369 S4-1b) in the gate's tool restore
// sandbox (ToolRestoreRun, the S3-1 path sy11a-arch restores in): the
// trusted dotnet under the run's bwrap, the real $HOME, the host packages
// root (NuGet's fallback folder) and the tool's own directory read-only, the
// repository, a per-run directory and the run's packages folder writable,
// and a network namespace of its own. The restore executes repository
// targets, so before this it ran them on the host with the host's packages
// root writable. The run's decision (TestSandboxDecision) is made on the
// first restore; its refusal, and every refusal of the restore's plan or of
// a bwrap that did not start, is the outcome's SandboxRefusal, reported as
// SYT-PREFLIGHT with exit 2 and never retried or answered by a restore on
// the host. On a platform the sandbox does not support the restore runs
// unsandboxed and says so on stderr (UnsandboxedPlatformLine).
internal static class TestRestore
{
    // The stderr line of a restore the sandbox does not cover.
    internal const string UnsandboxedPlatformLine = "sy11a-test: the restore runs unsandboxed: the build sandbox does not support this platform (decision 0009, #1369)";

    private const string RunDirectoryPrefix = "sy11a-test-restore-";

    // Restores `target` (#204: the package props that supply the test facts,
    // `IsTestProject` and the rest, exist only after the restore, so an
    // unrestored repository would read an empty graph and exit clean - a
    // gate bypass): null on success, else the failed restore (SY-BUILD) or
    // the refusal (SYT-PREFLIGHT, exit 2). `workingDirectory` is where an unsandboxed restore starts (a
    // sandboxed one starts in the repository the plan binds, #1473).
    public static async Task<TestRestoreOutcome?> RunAsync(
        string target,
        string workingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        if (await sandbox.PrepareAsync(cancellationToken).ConfigureAwait(false) is { } decisionRefusal)
        {
            return TestRestoreOutcome.Refused(decisionRefusal);
        }

        ToolRestoreRequest request = new(
            dotnetPath,
            ToolRestoreRun.Arguments(Path.GetFullPath(target), globalProperties: null),
            sandbox.RepositoryRoot,
            workingDirectory,
            AppContext.BaseDirectory,
            Workspace: null,
            RunDirectoryPrefix,
            UnsandboxedPlatformLine,
            sandbox.BubblewrapPath,
            sandbox.Network,
            sandbox.Packages);
        // #1368 C8: the restore is the `restore` phase (a stderr line only).
        ToolRestoreResult result = await PhaseTiming.TimeAsync(
            "restore",
            async () => await ToolRestoreRun.RunAsync(request, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (result.SandboxRefusal is { } refusal)
        {
            return TestRestoreOutcome.Refused(refusal);
        }

        BuildProcessResult process = result.Process!;
        return process.ExitCode is 0 ? null : new TestRestoreOutcome(new BuildResult(process.ExitCode, process.Output), SandboxRefusal: null);
    }
}
