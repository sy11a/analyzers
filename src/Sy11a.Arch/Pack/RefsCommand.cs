using System.CommandLine;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// `sy11a-arch refs <symbol> [--target ...]` (case 0005 R-005).
//
// The on-demand references query: one section ("References"), no budget,
// same Markdown format as the pack. The argument is a documentation id or a
// fully qualified name, resolved through `SymbolResolver`. Each item is one
// reference location from `SymbolFinder.FindReferencesAsync`. Declarations
// are not references. Zero matches gives the heading plus a
// `- no references` item.
//
// Empty argument: exit 2 with the hint line. Resolver Unknown or Ambiguous
// propagates the resolver's wording (exit 1).
//
// Profile mode (case 0006, R-050): `--workspace <ws>`
// loads the workspace through `ArchCommandTarget`, refuses a target
// combined with `--workspace`, and adds the ` | profile` part to the
// header. The references section has no debt or metric items, so no
// other profile-only behaviour applies.
internal static class RefsCommand
{
    public static Command BuildCommand()
    {
        Option<string?> target = new("--target")
        {
            Description = "Solution, project file or directory to load; defaults to the current directory",
            Arity = ArgumentArity.ZeroOrOne,
        };

        Option<string?> workspace = new("--workspace")
        {
            Description = "Profile-mode workspace directory: holds gate.json and architecture.yaml (case 0006 R-050)",
        };

        Argument<string> argument = new("symbol")
        {
            Description = "A documentation id (T:..., M:...) or a fully qualified name",
            Arity = ArgumentArity.ExactlyOne,
        };

        Command command = new("refs", "Print the references to a symbol (case 0005 R-005)")
        {
            target,
            workspace,
            argument,
        };

        command.SetAction(CreateAction(target, argument, workspace));

        return command;
    }

    // The action of the command: the option values are read here and the
    // references query runs in the same lambda, so the command has one async
    // entry point with work after its awaits.
    private static Func<ParseResult, CancellationToken, Task<int>> CreateAction(
        Option<string?> target,
        Argument<string> argument,
        Option<string?> workspace)
    {
        return async (parseResult, cancellationToken) =>
        {
            string? targetValue = parseResult.GetValue(target);
            string argumentValue = parseResult.GetValue(argument) ?? string.Empty;
            string? workspaceValue = parseResult.GetValue(workspace);

            if (string.IsNullOrWhiteSpace(argumentValue))
            {
                await Console.Error.WriteLineAsync("sy11a-arch: refs needs a symbol argument", cancellationToken).ConfigureAwait(false);
                await Console.Error.WriteLineAsync("hint: give a documentation id (T:..., M:...) or a fully qualified name", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            ArchLoadedContext? context = await ArchCommandTarget.ResolveAsync(targetValue, workspaceValue, gatherUses: false, cancellationToken).ConfigureAwait(false);
            if (context is null)
            {
                return 2;
            }

            if (context.Result is LoadCommandResult.Failed failed)
            {
                await Console.Error.WriteLineAsync(failed.Message, cancellationToken).ConfigureAwait(false);
                return failed.ExitCode;
            }

            LoadCommandResult.Ready ready = (LoadCommandResult.Ready)context.Result;
            SymbolOutcome outcome = SymbolResolver.Resolve(argumentValue, ready.Loaded, cancellationToken);
            if (outcome is not SymbolOutcome.Resolved resolved)
            {
                return await QueryHelpers.PrintResolverErrorAsync(outcome).ConfigureAwait(false);
            }

            string output = await PackOutput.BuildForRefsAsync(resolved.Symbol, ready.Loaded, context.RepositoryRoot, context.Profile, cancellationToken).ConfigureAwait(false);
            Console.Write(output);
            return 0;
        };
    }
}