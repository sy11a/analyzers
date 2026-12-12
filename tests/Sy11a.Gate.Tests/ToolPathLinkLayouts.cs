namespace Sy11a.Gate.Tests;

/// <summary>
/// #1510, #1511: the linked <c>--tool-path</c> layout the link-refusal rows of GateToolDirectories.ToolPathFolder plant, in the
/// gate's unit rows (<c>GateToolDirectoriesToolPathFolderTests</c>) and in the lint's plan rows (Sy11a.Lint.Tests'
/// <c>BuildSandboxPlanToolPathFolderTests</c>): linked into Sy11a.Lint.Tests, not copied (SYA1201).
/// </summary>
internal static class ToolPathLinkLayouts
{
    /// <summary>
    /// Plants <c>&lt;root&gt;/real</c>, whose <c>.store/sy11a.lint</c> is a link cycle (a tool directory below it never
    /// resolves, so it keeps its spelling), and <c>&lt;root&gt;/linked</c>, a link to <c>&lt;root&gt;/real</c>; answers the
    /// real <c>&lt;path&gt;</c> and the linked one.
    /// </summary>
    public static (string Real, string Linked) OverAnUnresolvableToolDirectory(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        string real = Path.Combine(root, "real");
        string cycle = Path.Combine(Directory.CreateDirectory(Path.Combine(real, ".store")).FullName, "sy11a.lint");
        _ = Directory.CreateSymbolicLink(cycle, cycle);
        string linked = Path.Combine(root, "linked");
        _ = Directory.CreateSymbolicLink(linked, real);
        return (real, linked);
    }
}
