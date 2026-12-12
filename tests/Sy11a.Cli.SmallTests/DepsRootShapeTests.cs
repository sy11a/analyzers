using System.CommandLine;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The shape of the sy11a-deps root after the fold onto the shared root
/// shape (case 0012, R-002): the root keeps its description and the
/// default --help action, and it carries the four subcommands its root file
/// (src/Sy11a.Deps/Cli/CliRoot.cs) adds — check, host, scan and mirror.
/// The deps root builds on the tool's runtime options (TimeProvider,
/// MirrorOptions, HostOptions), which are the tool's internals granted to
/// its own test projects only, so this file asserts what the root builder
/// itself guarantees: the description, the help action and the command
/// names. The shape is built here from the file's declarations and every
/// assertion parses in this process; no command line runs.
/// </summary>
public sealed class DepsRootShapeTests
{
    private const string Project = "Sy11a.Deps";

    /// <summary>
    /// The description the deps root gives the shared root shape today
    /// (src/Sy11a.Deps/Cli/CliRoot.cs).
    /// </summary>
    private const string RootDescriptionText = "sy11a-deps: known vulnerabilities in dependencies and the platform";

    /// <summary>
    /// The subcommands the deps root adds today: the command each builder
    /// its root file names declares in its own file.
    /// </summary>
    private static readonly string[] _subcommands = ["check", "host", "scan", "mirror"];

    [Fact]
    public void The_root_carries_its_four_subcommands()
    {
        // The root file adds check, host, scan, mirror in this order; SubcommandNames
        // reads that order, so the unsorted comparison pins it (g965o minor 1).
        Assert.Equal(
            _subcommands,
            ToolRootFile.SubcommandNames(Project),
            StringComparer.Ordinal);

        RootCommand root = TheDeclaredRoot();

        Assert.Equal(
            _subcommands.Order(StringComparer.Ordinal),
            root.Subcommands.Select(static command => command.Name).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_root_keeps_its_description_and_the_default_help_actionAsync()
    {
        RootCommand root = TheDeclaredRoot();

        Assert.Equal(RootDescriptionText, root.Description);
        Assert.NotNull(root.Action);

        await RootShapeParse.ShowsTheRootHelpAsync(root, RootDescriptionText, _subcommands);

        // Without a command the root runs its own action: the default help.
        RootShapeParse.WithoutACommandTheRootParsesToItsOwnAction(root);
    }

    /// <summary>
    /// The deps root, rebuilt in this process with the declarations the
    /// tool's root file makes: the description it gives the shared root
    /// shape and the commands its builders declare. The commands carry
    /// their names only — the options and the handlers inside them are the
    /// commands' own shape, not the root's.
    /// </summary>
    private static RootCommand TheDeclaredRoot()
        => CliRootShape.Build(ToolRootFile.RootDescription(Project), [.. ToolRootFile.SubcommandNames(Project).Select(static name => new Command(name))]);
}
