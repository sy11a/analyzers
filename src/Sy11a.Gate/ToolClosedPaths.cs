namespace Sy11a.Gate;

// What one of sy11a-arch's tool sandboxes closes beyond its own roots: the
// paths it binds read-only and the directories it pins (SandboxRootPin),
// so that the code it runs cannot change what the gate reads after it -
// the repository's git state (ToolGitDirectories, #1441).
internal sealed record ToolClosedPaths(IReadOnlyList<string> ReadOnly, IReadOnlyList<SandboxRootPin> Pins)
{
    // Nothing to close.
    internal static ToolClosedPaths None { get; } = new([], []);
}
