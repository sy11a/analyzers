using System.CommandLine;

namespace Sy11a.Cli;

/// <summary>
/// The command set the CLI tools share (case 0012, R-003): the root command
/// with its description and the default --help action, and the check
/// command with the shared options and the positional argument. A tool
/// builds the set with its own texts, adds the commands and the options it
/// has on its own, and wires its own handler into the check command; the
/// option names, the descriptions, the defaults and the arities are the ones
/// the tools had before the fold.
/// </summary>
public sealed class CliCommandSet
{
    private CliCommandSet(RootCommand root, CliCheckCommand check)
    {
        Root = root;
        Check = check;
    }

    /// <summary>
    /// The root command: the tool's description and the default --help
    /// action. The tool adds its own commands to it.
    /// </summary>
    public RootCommand Root { get; }

    /// <summary>
    /// The check command: the shared options and the positional argument.
    /// </summary>
    public CliCheckCommand Check { get; }

    /// <summary>
    /// Builds the shared command set of one tool: the root command with the
    /// tool's description and the default --help action, and the check
    /// command with the shared options and the positional argument.
    /// </summary>
    /// <param name="text">The tool's own texts: the descriptions the set shows.</param>
    /// <returns>The command set the tool wires its handler into.</returns>
    public static CliCommandSet Build(CliCommandSetText text)
    {
        ArgumentNullException.ThrowIfNull(text);

        CliCheckCommand check = CliCheckCommand.Build(text);

        RootCommand root = CliRootShape.Build(text.RootDescription, check.Command);

        return new CliCommandSet(root, check);
    }
}
