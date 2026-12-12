namespace Sy11a.Gate;

// One tool restore (#1369 S4-1a, ToolRestoreRun.RunAsync). `Arguments` are
// the restore's ArgumentList entries (ToolRestoreRun.Arguments);
// `UnsandboxedWorkingDirectory` is where the restore starts off the
// sandboxed platform (a sandboxed one starts in the repository the plan
// binds, #1473); `ToolDirectory` is the running tool's own directory, bound
// read-only (#1369 S3-2); `Workspace` the profile workspace of a
// `--workspace` run (#1447), null outside profile mode; `RunDirectoryPrefix`
// names the restore's own per-run directory; `UnsandboxedPlatformLine` is
// the tool's stderr line of a restore the sandbox does not cover. The
// bwrap, the network programs and the packages come from the run's one
// decision (ToolSandboxDecision, ToolRestoreRun.DecideWithPackagesAsync).
public sealed record ToolRestoreRequest(
    string DotnetPath,
    IReadOnlyList<string> Arguments,
    string RepositoryRoot,
    string UnsandboxedWorkingDirectory,
    string ToolDirectory,
    string? Workspace,
    string RunDirectoryPrefix,
    string UnsandboxedPlatformLine,
    string? BubblewrapPath,
    RestoreNetworkPrograms? Network,
    ToolPackages? Packages);
