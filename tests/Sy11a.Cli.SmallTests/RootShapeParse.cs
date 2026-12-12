using System.CommandLine;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The arrangement the root-shape files share (case 0012, R-002): whatever
/// description a tool gives the shared root shape and whatever commands it
/// adds to it, the root shows its help and parses without a command to its
/// own action the same way. The shape files keep pinning their own root's
/// texts; the checks below hold what the root shape guarantees, written
/// once. Every assertion parses in this process; no command line runs.
/// </summary>
internal static class RootShapeParse
{
    /// <summary>
    /// The root's help: it exits zero and shows the description the tool
    /// gives its root and every command the root carries.
    /// </summary>
    /// <param name="root">The root, built with a tool's declarations.</param>
    /// <param name="rootDescription">The description the tool gives its root.</param>
    /// <param name="commandNames">The names of the commands the root carries.</param>
    public static async Task ShowsTheRootHelpAsync(RootCommand root, string rootDescription, IReadOnlyList<string> commandNames)
    {
        (int exitCode, string help) = await RootHelpAsync(root);

        Assert.Equal(0, exitCode);
        Assert.Contains(rootDescription, help, StringComparison.Ordinal);
        Assert.All(commandNames, name => Assert.Contains(name, help, StringComparison.Ordinal));
    }

    /// <summary>
    /// Runs the root's help and gives back its exit code and the help text it wrote.
    /// </summary>
    /// <param name="root">The root, built with a tool's declarations.</param>
    /// <returns>The exit code of the help run and the help text.</returns>
    public static async Task<(int ExitCode, string Help)> RootHelpAsync(RootCommand root)
    {
        await using StringWriter writer = new();
        int exitCode = await root.Parse(["--help"]).InvokeAsync(new InvocationConfiguration { Output = writer }, TestContext.Current.CancellationToken);
        return (exitCode, writer.ToString());
    }

    /// <summary>
    /// Without a command the root parses without errors to itself, and the
    /// parse gives the root's own action (the default help).
    /// </summary>
    /// <param name="root">The root, built with a tool's declarations.</param>
    public static void WithoutACommandTheRootParsesToItsOwnAction(RootCommand root)
    {
        ParseResult parsed = root.Parse([]);

        Assert.Empty(parsed.Errors);
        Assert.Same(root, parsed.CommandResult.Command);
        Assert.NotNull(parsed.Action);
    }
}
