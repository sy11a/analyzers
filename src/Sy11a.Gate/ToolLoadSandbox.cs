namespace Sy11a.Gate;

// #1369 S2b: the sandbox plan of sy11a-arch's workspace load - the child
// that runs the MSBuildWorkspace design-time build, the projects' source
// generators and the project evaluation, all of which execute repository
// code (targets, inline tasks, generators). It is the restore's plan
// (ToolRestoreSandbox) with the packages made read-only and the tool itself
// added read-only:
//   - read-only: the real $HOME (the early bind), the trusted dotnet's real
//     directory, the run's packages folder (ToolPackages.RunFolder, #1369
//     S3; the restore before the load wrote it, the load only reads it, so
//     a design-time write into it fails the load, decision 0009's "a build
//     that writes into the packages folder stops working"; it is per-run
//     and deleted after the load, so nothing reaches a later run), the
//     host's packages root (NuGet's fallback folder, below), and the
//     tool directory (Sy11a.Arch.dll and its dependencies: the child is
//     that tool, and repository code must not rewrite what the child or a
//     later run executes - also when the directory lies inside the
//     repository, as in the self-check from bin/, because the read-only
//     binds mount after the writable ones, BuildSandboxArguments), and the
//     repository's git state (ToolGitDirectories, #1441: the host reads
//     the --affected change set, the clone baseline and the coupling log
//     from git after the load, so design-time code must not rewrite a ref
//     or an object; the repository and its git directories are pinned),
//     and the host's packages root, also under $HOME (ToolHostPackagesRoot,
//     #1369 S3, #1425: the load reads warm packages there in place, and a
//     concurrent lint run builds against the analyzers it verified there),
//     the gate's installed tool folders beside the tool directory
//     (GateToolDirectories, #1369 S3-2: every version of
//     sy11a.{lint,arch,test,docs} in the tool's store, writable through
//     --dev-bind / / outside $HOME), and the profile workspace of a
//     `--workspace` run, pinned too (ProfileWorkspaceBind, #1447);
//   - writable: the repository (the design-time build writes obj/) and the
//     run directory (the request and the result);
//   - the per-run $HOME throwaways of ToolRestoreHome (~/.dotnet, a cold
//     ~/.nuget), as in the restore;
//   - no HTTP cache: the load does not restore.
// The namespaces (PID, IPC, a new session, --die-with-parent, the closed
// /tmp and /run, #1465) are BuildSandboxArguments', unchanged, and the load
// gets no network at all (#1437, `--unshare-net`): it does not restore, so
// the plan leaves BuildSandbox.OwnNetwork null. The caller
// passes the SAME bwrap path its restore ran under (one sandbox decision per
// load) and starts the child through BuildProcess, which applies the
// GateEnvironment allowlist and runs the trusted dotnet by its full path.
//
// The refusals are the restore's (ToolSandboxPlan), in this plan's subject,
// plus the tool directory's (ToolSandboxPlan.ToolDirectory, shared with
// the restore since #1369 S3-2) and GateToolDirectories': it must resolve through its links, must not be
// a file system root, must be a directory, and must not be or contain $HOME,
// the repository or the run directory (a read-only bind there would close
// them), the git state's (ToolGitDirectories) and the host packages
// root's (ToolHostPackagesRoot). All of them come before
// anything is created (but a missing host root, which ToolHostPackagesRoot
// creates owner-only), and ToolRestoreHome removes the mount points it
// created when it fails part way. Every refusal is a
// BuildSandboxException the caller maps to SY-SANDBOX.
//
// The caller is ToolLoadRun (#1369 S4-2a; sy11a-arch's LoadChildProcess
// since S2b): the arch's child is started from the tool directory's real
// path this plan returns.
public static class ToolLoadSandbox
{
    // The subject the refusals name.
    public const string SandboxSubject = "the load sandbox";


    // The plan for one workspace load: `bubblewrapPath` the bwrap the
    // restore of the same load resolved (BuildSandboxProbe.ResolveAvailableAsync),
    // `dotnetPath` the trusted dotnet the child runs (DotnetHost.Resolve),
    // `runDirectory` a directory of the caller's own
    // (ToolSandboxPlan.CreateRunDirectory), `packages` the load's packages
    // (ToolPackages.ForRun: the run folder the restore wrote, and the host
    // root), and `toolDirectory` the directory of the tool
    // the child re-executes. The answer carries the sandbox and the tool
    // directory's REAL path, the one bound read-only: the caller starts the
    // child from that path, never from its own spelling.
    // `workspace` is the profile workspace of a `--workspace` run (#1447,
    // ProfileWorkspaceBind: bound read-only and pinned), null outside
    // profile mode. `sandboxSubject` is the subject the refusals name
    // (#1369 S4-2a: SandboxSubject for the arch's workspace load, the
    // caller's own for another tool's load sandbox). `overlayTool` (#1536)
    // mounts the tool directory as an identity tmpfs overlay instead of a
    // plain read-only bind: a load step that builds the tree the tool's own
    // project sits in (sy11a-test's build step, whose solution builds
    // Sy11a.Test's bin - the directory the tool runs from) writes into that
    // directory through MSBuild's copy targets, and the writes must neither
    // fail the build on the read-only bind (MSB3021, #1536) nor reach the
    // real tool directory; the overlay's read-only lower layer keeps the
    // real directory as it was and its upper layer dies with the sandbox.
    public static ToolLoadPlan Prepare(string bubblewrapPath, string repositoryRoot, string runDirectory, string dotnetPath, ToolPackages packages, string toolDirectory, string? workspace, string sandboxSubject = SandboxSubject, bool overlayTool = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolDirectory);
        ToolSandboxRoots roots = ToolSandboxPlan.Resolve(bubblewrapPath, repositoryRoot, runDirectory, dotnetPath, packages, sandboxSubject);
        ToolPlanPaths paths = ToolSandboxPlan.ClosePaths(roots, toolDirectory, workspace, runFolderReadOnly: true, sandboxSubject: sandboxSubject);

        RestoreHome home = ToolRestoreHome.Prepare(roots.Home, roots.Run, paths.ReadOnly, paths.Writable, sandboxSubject);
        BuildSandbox sandbox = ToolSandboxPlan.Sandbox(bubblewrapPath, roots, paths.Mounts(home), sandboxSubject, ownNetwork: null, overlayTool);
        return new ToolLoadPlan(sandbox, paths.Tool);
    }

    // The sandbox of Prepare alone, for a caller that starts nothing from
    // the tool directory (the plan's shape and refusal rows).
    public static BuildSandbox Plan(string bubblewrapPath, string repositoryRoot, string runDirectory, string dotnetPath, ToolPackages packages, string toolDirectory, string? workspace, string sandboxSubject = SandboxSubject, bool overlayTool = false)
        => Prepare(bubblewrapPath, repositoryRoot, runDirectory, dotnetPath, packages, toolDirectory, workspace, sandboxSubject, overlayTool).Sandbox;
}
