namespace Sy11a.Gate;

// One tool load start (#1369 S4-2a, ToolLoadRun): the shape of
// ToolRestoreRequest without the network (the load sandbox has none, #1437)
// and without the arguments (the arch builds them from the plan's tool
// directory, ToolLoadRun.RunAsync takes them apart). `UnsandboxedWorkingDirectory`
// is where the child starts off the sandboxed platform (a sandboxed one
// starts in the repository the plan binds, #1473); `ToolDirectory` is the
// running tool's own directory, bound read-only; `Workspace` the profile
// workspace of a `--workspace` run (#1447), null outside profile mode;
// `UnsandboxedPlatformLine` is the tool's stderr line of a load the sandbox
// does not cover; `NoBubblewrapRefusal` and `NoPackagesRefusal` are the
// tool's own texts of a Linux run with no bwrap and of a sandboxed run with
// no packages of its run; `SandboxSubject` is the subject the plan's
// refusals name (ToolLoadSandbox.SandboxSubject for the arch). The bwrap
// and the packages come from the run's one decision
// (ToolRestoreRun.DecideWithPackagesAsync), the same the restore ran under.
// `OverlayTool` (#1536, false for every load but sy11a-test's build step)
// mounts the tool directory as an identity tmpfs overlay
// (ToolLoadSandbox.Prepare) instead of a plain read-only bind: the step
// that builds the tree the tool's own project sits in writes MSBuild's
// copy-target outputs into the project's bin - the tool's own directory -
// and those writes must neither fail the build on the read-only bind
// (MSB3021, #1536) nor reach the real tool directory.
public sealed record ToolLoadRequest(
    string DotnetPath,
    string RepositoryRoot,
    string UnsandboxedWorkingDirectory,
    string ToolDirectory,
    string? Workspace,
    string UnsandboxedPlatformLine,
    string NoBubblewrapRefusal,
    string NoPackagesRefusal,
    string SandboxSubject,
    string? BubblewrapPath,
    ToolPackages? Packages,
    bool OverlayTool = false);
