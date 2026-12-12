using System.CommandLine;
using Sy11a.Cli;
using Sy11a.Gate;

namespace Sy11a.Docs.Cli;

internal static class CliRoot
{
    public static RootCommand Build()
    {
        CliCommandSet commands = CliCommandSet.Build(new CliCommandSetText
        {
            RootDescription = "sy11a-docs: gate for a repository's AI layer",
            CheckDescription = "Check the repository's AI layer (skeleton: no rules yet)",
            FullDescription = "Check every AI item of the repository",
            AffectedDescription = "Check only the AI items the change touches (vs --base or origin/HEAD)",
            BaseDescription = "Git ref to diff against (with --affected)",
            TargetName = "repo-root",
            TargetDescription = "Repository root to check; defaults to the current directory's git top level",
        });

        CliCheckCommand check = commands.Check;
        check.Command.SetAction(CheckAction(check));

        return commands.Root;
    }

    // The action of the check command: the body of the check, with the
    // command it reads the options of.
    //
    // The body is the action itself: an action that only awaits a method
    // of its own would be an async state machine with nothing to do, and
    // the gate reads a method group as no action at all.
    private static Func<ParseResult, CancellationToken, Task<int>> CheckAction(CliCheckCommand check)
    {
        return async (parseResult, cancellationToken) =>
        {
            bool isFull = parseResult.GetValue(check.Full);
            bool isAffected = parseResult.GetValue(check.Affected);
            string? outputValue = parseResult.GetValue(check.Output);
            string? repoRootValue = parseResult.GetValue(check.Target);

            // The tokens of the command line, as the tool read them: the bare '--' ends the options, and a
            // token that stands at it or behind it is a value, not an option (#836). The text of a token is the
            // string it renders as, and not its Value: the Value is a type of System.CommandLine.Parsing, which
            // the DocsCli layer of architecture.yaml does not allow.
            List<string> tokens = [.. parseResult.Tokens.Select(static token => $"{token}")];

            // System.CommandLine binds an unknown option to the optional repo-root argument, so a path that is
            // shaped like an option is an error of the command line: the tool exits 2 (R-002, #725) instead of
            // checking a directory named after the option. The check reads the parsed value here and not in a
            // validator: a validator needs the types of System.CommandLine.Parsing, which the DocsCli layer of
            // architecture.yaml does not allow. The tokens tell where the value stood: a value that follows the
            // bare '--' is a path, not an option (#836).
            if (repoRootValue is not null && CliTokens.OptionShapedError(repoRootValue, tokens) is { } optionError)
            {
                await Console.Error.WriteLineAsync("sy11a-docs: " + optionError, cancellationToken).ConfigureAwait(false);
                return 2;
            }

            if (isFull == isAffected)
            {
                await Console.Error.WriteLineAsync("sy11a-docs: exactly one of --full or --affected is required", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            if (isAffected)
            {
                await Console.Error.WriteLineAsync("sy11a-docs: --affected is not implemented yet (case 0009 slice 19)", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            return await DocsCheck.RunFullAsync(repoRootValue, outputValue, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
        };
    }
}
