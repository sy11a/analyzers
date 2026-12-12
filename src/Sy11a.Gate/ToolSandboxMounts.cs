namespace Sy11a.Gate;

// What one of sy11a-arch's tool sandboxes mounts beyond the checked roots
// (ToolSandboxRoots): the prepared $HOME (ToolRestoreHome), the paths bound
// read-only and writable, and what the git directories and the profile
// workspace close (ToolClosedPaths), and the tool directory's real path
// (ToolSandboxPlan.ToolDirectory), whose gate store the plan pins (#1508).
// ToolSandboxPlan.Sandbox builds the restore's and the load's BuildSandbox
// from it.
internal sealed record ToolSandboxMounts(
    RestoreHome Home,
    IReadOnlyList<string> ReadOnly,
    IReadOnlyList<string> Writable,
    ToolClosedPaths Git,
    ToolClosedPaths ProfileWorkspace,
    string Tool);
