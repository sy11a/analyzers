using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Cli;

// The one `dotnet restore <target>` of a load (#1369, decision 0009). The
// decision and the run live in the gate (#1369 S4-1a: ToolSandboxDecision,
// ToolRestoreRun, which say how the restore is sandboxed and where it
// writes), shared with sy11a-test; this class maps them onto the load. The
// lint's fail-closed rules hold: no usable bwrap on Linux is SY-SANDBOX
// (exit 2) before anything runs, a plan that cannot be built or a bwrap that
// failed at run time is SY-SANDBOX too, and none of them is retried or
// answered by a restore on the host. On a platform the sandbox does not
// support the restore runs unsandboxed and says so on stderr
// (UnsandboxedPlatformLine). The outcome carries the failure the loader
// returns (null on success). The loader owns the load's packages (#1369 S3,
// ToolPackages: it creates them with the decision, DecideAsync, and deletes
// them after the load), and the sandboxed load child reads both of their
// folders. The sandbox decision is made once per load: the restores and the
// load child run under the same bwrap.
internal static class RestoreRunner
{
    private const string RunDirectoryPrefix = "sy11a-arch-restore-";

    private const string RunFolderPrefix = "sy11a-arch-packages-";

    // The stderr line of a restore the sandbox does not cover (the lint
    // reports the same case as its run-info sandbox line "none (platform)").
    internal const string UnsandboxedPlatformLine = "sy11a-arch: the restore runs unsandboxed: the build sandbox does not support this platform (decision 0009, #1369)";

    // The one sandbox decision of a load (#1369 S2b, ToolSandboxDecision):
    // the restores and the load child after them run under the same
    // resolved bwrap. No usable bwrap on Linux is the SY-SANDBOX refusal;
    // an unsupported platform is no bwrap and no refusal (the steps run
    // unsandboxed and say so).
    public static async Task<LoadSandboxDecision> DecideSandboxAsync(string repositoryRoot, CancellationToken cancellationToken) =>
        LoadDecisionOf(await ToolSandboxDecision.DecideAsync(repositoryRoot, cancellationToken).ConfigureAwait(false));

    // One restore under the load's decision (DecideSandboxAsync, which
    // refused already when it carries a refusal); the decision's Workspace
    // is the profile workspace the restore sandbox binds read-only (#1447),
    // and `packages` the load's packages (DecideAsync; null off the
    // sandboxed platform).
    public static async Task<RestoreOutcome> RunAsync(
        string targetFullPath,
        string workingDirectory,
        string repositoryRoot,
        IReadOnlyDictionary<string, string>? globalProperties,
        LoadSandboxDecision decision,
        ToolPackages? packages,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        string fullTarget = Path.GetFullPath(targetFullPath);
        ToolRestoreRequest request = new(
            DotnetHost.Resolve(),
            ToolRestoreRun.Arguments(fullTarget, globalProperties),
            repositoryRoot,
            workingDirectory,
            AppContext.BaseDirectory,
            decision.Workspace,
            RunDirectoryPrefix,
            UnsandboxedPlatformLine,
            decision.BubblewrapPath,
            decision.Network,
            packages);
        ToolRestoreResult result = await ToolRestoreRun.RunAsync(request, cancellationToken).ConfigureAwait(false);
        return result.SandboxRefusal is { } refusal
            ? new RestoreOutcome(SandboxFailure(refusal))
            : new RestoreOutcome(FailureOf(fullTarget, result.Process!));
    }

    private static LoadOutcome.Failed? FailureOf(string fullTarget, BuildProcessResult result)
    {
        if (result.ExitCode is 0)
        {
            return null;
        }

        string exitCode = result.ExitCode.ToString(CultureInfo.InvariantCulture);
        return new LoadOutcome.Failed($"dotnet restore {fullTarget} failed (exit {exitCode}). Output tail:{Environment.NewLine}{OutputTail.Tail(result.Output, 20)}");
    }

    private static LoadOutcome.Failed SandboxFailure(string message) =>
        new(ToolRestoreRun.RefusalPrefix + message, LoadOutcome.SandboxRuleId);

    private static LoadSandboxDecision LoadDecisionOf(ToolSandboxDecision decision) =>
        new(decision.BubblewrapPath, decision.Refusal is { } refusal ? SandboxFailure(refusal) : null, Workspace: null, decision.Network);

    // #1369 S3: the load's sandbox decision and, on the sandboxed platform,
    // its packages (ToolRestoreRun.DecideWithPackagesAsync, the run folder
    // named `sy11a-arch-packages-`). A refusal of either is the decision's
    // Refusal (SY-SANDBOX), and nothing is created then. Off the sandboxed
    // platform the packages are null: the restore and the load use the
    // host's own folder.
    public static async Task<(LoadSandboxDecision Decision, ToolPackages? Packages)> DecideAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        (ToolSandboxDecision decision, ToolPackages? packages) = await ToolRestoreRun.DecideWithPackagesAsync(repositoryRoot, RunFolderPrefix, ToolPackages.ArchSandboxes, cancellationToken).ConfigureAwait(false);
        return (LoadDecisionOf(decision), packages);
    }

    // One restore's answer: the failure, null on success. The packages it
    // wrote into are the load's own (DecideAsync), not handed back.
    internal sealed record RestoreOutcome(LoadOutcome.Failed? Failure);
}
