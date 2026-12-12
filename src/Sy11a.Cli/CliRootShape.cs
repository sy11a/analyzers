using System.CommandLine;

namespace Sy11a.Cli;

/// <summary>
/// The root shape the CLI tools share (case 0012, R-002): a root command
/// with the tool's description, the commands it has, and the default
/// --help action. The tools whose commands are not the shared check shape
/// build their root here, and so does the shared command set, so the help
/// action exists once.
/// </summary>
public static class CliRootShape
{
    /// <summary>
    /// Builds the root command of one tool: the tool's description, its
    /// commands, in the order the help shows them, and the default --help
    /// action shown when the tool is called without a command.
    /// </summary>
    /// <param name="description">The tool's description the root help shows.</param>
    /// <param name="commands">The tool's commands.</param>
    /// <returns>The root command the tool runs.</returns>
    public static RootCommand Build(string description, params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(commands);

        RootCommand root = [with(description), .. commands];

        root.SetAction(ShowHelpAction(root));
        return root;
    }

    // The default --help action: the root command's own help, shown when the
    // tool is called without a command. The body lives in the lambda the
    // command line takes, so the action is the flow and not a forwarder.
    // The parse is the one the tool's own command line makes, so the help is
    // the one it shows.
    private static Func<ParseResult, CancellationToken, Task<int>> ShowHelpAction(RootCommand root)
    {
        return async (_, cancellationToken) =>
        {
            ParseResult help = root.Parse(["--help"]);
            // The help's own exit code is not the action's answer (the action
            // returns 0), so the invocation is awaited as a Task and its value
            // dropped.
            Task helpTask = help.InvokeAsync(configuration: null, cancellationToken);
            await helpTask.ConfigureAwait(false);
            return 0;
        };
    }
}
