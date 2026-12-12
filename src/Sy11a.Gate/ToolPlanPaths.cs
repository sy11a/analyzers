namespace Sy11a.Gate;

// The paths both of sy11a-arch's tool sandboxes resolve the same way
// (ToolSandboxPlan.ClosePaths): the tool directory's real path, what the
// git directories and the profile workspace close (ToolClosedPaths), and
// the paths bound writable and read-only. Mounts adds the prepared $HOME
// (ToolRestoreHome), decided after them.
internal sealed record ToolPlanPaths(
    string Tool,
    ToolClosedPaths Git,
    ToolClosedPaths ProfileWorkspace,
    IReadOnlyList<string> Writable,
    IReadOnlyList<string> ReadOnly)
{
    // The mounts of the plan over the prepared `home`.
    internal ToolSandboxMounts Mounts(RestoreHome home) => new(home, ReadOnly, Writable, Git, ProfileWorkspace, Tool);
}
