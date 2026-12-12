using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Test.Cli;

// The one place a sandboxed step of a sy11a-test run is set up (#1369
// S4-2b): the graph read (TestGraphRead) and the build (TestBuild), and
// the vacuity base tree's build after them (S4-3). Each step runs in the
// gate's tool load sandbox (ToolLoadRun, ToolLoadSandbox) under the run's
// one decision (TestSandboxDecision): the real $HOME, the trusted dotnet,
// the run's packages folder, the host's packages root, the git state and
// the tool's own directory read-only, the repository and the step's own
// run directory writable, no network, the PID namespace and
// --die-with-parent. The run's temp root is bound by no sandbox (F4): a
// step writes into a folder of its own run directory, and the host copies
// that folder's regular files back (ToolRunOutput.CopyBack) and deletes
// the run directory after the step. Every refusal starts with the step's
// RefusalPrefix and is reported as SYT-PREFLIGHT, exit 2, never retried
// and never answered on the host.
internal static class TestSandboxStep
{
    // How the plan's refusals name the sandbox of a sy11a-test step.
    internal const string Subject = "the build sandbox of sy11a-test";

    // The text every refusal of the step `step` ("graph read", "build")
    // starts with.
    public static string RefusalPrefix(string step) => "the build sandbox cannot run the " + step + ": ";

    // The load request of one step under the run's decision: the tool's
    // own directory read-only, no profile workspace, and the step's own
    // texts of an unsandboxed platform, of Linux with no bwrap and of a
    // sandboxed step with no packages of its run. `overlayTool` (#1536) is
    // the build step's own: the tool directory mounts as an identity tmpfs
    // overlay instead of a read-only bind, because the build writes its
    // copy-target outputs into the project whose bin is the tool's own
    // directory; every other step (the graph read) keeps the read-only
    // bind, which evaluation never writes.
    public static ToolLoadRequest Request(TestSandboxDecision sandbox, string dotnetPath, string unsandboxedWorkingDirectory, string step, bool overlayTool = false)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        return new ToolLoadRequest(
            dotnetPath,
            sandbox.RepositoryRoot,
            unsandboxedWorkingDirectory,
            AppContext.BaseDirectory,
            Workspace: null,
            $"sy11a-test: the {step} runs unsandboxed: the build sandbox does not support this platform (decision 0009, #1369)",
            $"the sandbox decision carries no bubblewrap for the {step}; on Linux sy11a-test never runs the {step} unsandboxed (decision 0009, #1369)",
            $"the sandboxed {step} has no packages folder of its run",
            Subject,
            sandbox.BubblewrapPath,
            sandbox.Packages,
            overlayTool);
    }

    // Whether the step runs on the host (decision 0009): off the sandboxed
    // platform, with no bwrap. Linux with no bwrap is refused by the plan
    // (ToolLoadRun.PlanAsync), never run here.
    public static bool RunsUnsandboxed(ToolLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.BubblewrapPath is null && !BuildSandboxProbe.IsSupportedPlatform;
    }

    // `path` (a file of the tool's own directory, spelled from
    // AppContext.BaseDirectory) in `boundToolDirectory`, the real path the
    // plan binds read-only (ToolLoadStart.ToolDirectory, #1369 S4-2b review
    // minor 2), so the sandboxed child is never handed a spelling the
    // sandbox does not bind. A path outside the tool's directory is the caller's and stays
    // as it is.
    public static string InToolDirectory(string path, string boundToolDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(boundToolDirectory);
        string spelled = Path.GetFullPath(AppContext.BaseDirectory);
        string full = Path.GetFullPath(path);
        return PathBoundary.IsUnderPath(full, spelled)
            ? Path.Combine(boundToolDirectory, Path.GetRelativePath(spelled, full))
            : full;
    }

    // The step's start under the run's decision: the decision's refusal
    // (memoized; normally the restore reported it first), else the step's
    // own run directory (`prefix`, for example "sy11a-test-graph-") or the
    // refusal of a temp folder that cannot hold it (#1384, #1422), in the
    // words of sy11a-test's sandboxes. Exactly one of the two is set; the
    // caller deletes the directory after the step.
    public static async Task<(DirectoryInfo? Run, string? Refusal)> OpenRunDirectoryAsync(TestSandboxDecision sandbox, string prefix, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        if (await sandbox.PrepareAsync(cancellationToken).ConfigureAwait(false) is { } decisionRefusal)
        {
            return (null, decisionRefusal);
        }

        try
        {
            return (ToolSandboxPlan.CreateRunDirectory(prefix, TestSandboxDecision.Sandboxes), null);
        }
        catch (BuildSandboxException ex)
        {
            return (null, ex.Message);
        }
    }
}
