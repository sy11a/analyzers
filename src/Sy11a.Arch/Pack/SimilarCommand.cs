using System.CommandLine;
using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// `sy11a-arch similar <file|symbol> [--target ...]` (case 0005 R-005).
//
// The on-demand reuse query: section 3 ("Reuse") only, no budget, same
// Markdown format as the pack. The argument is one of:
//   - a path to an existing `.cs` file of the solution: the root type
//     ids are the `T:` doc ids of the types declared in that file
//     (gathered by `TouchedSetBuilder`);
//   - a documentation id or fully qualified name: resolved through
//     `SymbolResolver`; the root type is the resolved type, or, for a
//     member, its containing type.
//
// A path that is not an existing `.cs` file (e.g. a plain namespace
// pattern) is treated as a symbol argument: the resolver owns the
// Unknown / Ambiguous wording and exit code.
//
// Empty argument: exit 2 with the hint line.
//
// Profile mode (case 0006, R-050): `--workspace <ws>`
// loads the workspace through `ArchCommandTarget`, refuses a target
// combined with `--workspace`, and adds the ` | profile` part to the
// header. The reuse section has no debt or metric items, so no other
// profile-only behaviour applies. File arguments keep resolving against
// the current directory (R-001).
internal static class SimilarCommand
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

        Argument<string> argument = new("argument")
        {
            Description = "A `.cs` path of the solution, a documentation id, or a fully qualified name",
            Arity = ArgumentArity.ExactlyOne,
        };

        Command command = new("similar", "Print the reuse candidates of a file or symbol (case 0005 R-005)")
        {
            target,
            workspace,
            argument,
        };

        command.SetAction(CreateAction(target, argument, workspace));

        return command;
    }

    // The action of the command: the option values are read here and the
    // reuse query runs in the same lambda, so the command has one async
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
                await Console.Error.WriteLineAsync("sy11a-arch: similar needs a file or symbol argument", cancellationToken).ConfigureAwait(false);
                await Console.Error.WriteLineAsync("hint: give an existing .cs path of the solution, a documentation id (T:..., M:...), or a fully qualified name", cancellationToken).ConfigureAwait(false);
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

            // A `.cs` path that exists on disk is treated as a file argument
            // and gathers its declared types; everything else (a documentation
            // id or a fully qualified name, including paths that don't end in
            // `.cs` or that point at a missing file) goes to the resolver.
            return await (IsExistingCsFile(argumentValue, context.WorkingDirectory)
                ? RunForFileAsync(argumentValue, ready, context.RepositoryRoot, context.WorkingDirectory, context.Profile, cancellationToken)
                : RunForSymbolAsync(argumentValue, ready, context.RepositoryRoot, context.Profile, cancellationToken)).ConfigureAwait(false);
        };
    }

    // An existing `.cs` file that is not a document of the loaded
    // solution is the builder's error (exit 2 with its own wording), not
    // a resolver miss: the resolver would print "unknown symbol
    // <path>" and exit 1, and the user would be told the path is a
    // symbol they never typed.
    private static async Task<int> RunForFileAsync(
        string argument,
        LoadCommandResult.Ready ready,
        string repositoryRoot,
        string workingDirectory,
        bool profileMode,
        CancellationToken cancellationToken)
    {
        BuildOutcome outcome = await TouchedSetBuilder.BuildAsync(
            ready.Loaded.Solution,
            repositoryRoot,
            workingDirectory,
            [argument],
            cancellationToken).ConfigureAwait(false);
        if (outcome is BuildOutcome.Failure)
        {
            return await QueryHelpers.PrintBuildFailureAsync(outcome).ConfigureAwait(false);
        }

        BuildOutcome.Ok ok = (BuildOutcome.Ok)outcome;
        IReadOnlyList<string> rootTypeIds = QueryHelpers.RootTypeIds(ok.Set);
        string output = PackOutput.BuildForSimilar(rootTypeIds, ready.Loaded, repositoryRoot, profileMode, cancellationToken);
        Console.Write(output);
        return 0;
    }

    private static async Task<int> RunForSymbolAsync(
        string argument,
        LoadCommandResult.Ready ready,
        string repositoryRoot,
        bool profileMode,
        CancellationToken cancellationToken)
    {
        SymbolOutcome symbol = SymbolResolver.Resolve(argument, ready.Loaded, cancellationToken);
        if (symbol is not SymbolOutcome.Resolved resolved)
        {
            return await QueryHelpers.PrintResolverErrorAsync(symbol).ConfigureAwait(false);
        }

        List<string> symbolRootTypeIds = RootTypeIdsForSymbol(resolved.Symbol);
        string symbolOutput = PackOutput.BuildForSimilar(symbolRootTypeIds, ready.Loaded, repositoryRoot, profileMode, cancellationToken);
        Console.Write(symbolOutput);
        return 0;
    }

    // The argument counts as a file only when it ends in `.cs` and the
    // path resolves to an existing file under the working directory.
    // Anything else (including a plain namespace pattern) goes to the
    // resolver.
    private static bool IsExistingCsFile(string argument, string workingDirectory)
    {
        if (!argument.EndsWith(".cs", StringComparison.Ordinal))
        {
            return false;
        }

        string candidate;
        try
        {
            string rooted = Path.IsPathFullyQualified(argument)
                ? argument
                : Path.Combine(workingDirectory, argument);
            candidate = Path.GetFullPath(rooted);
        }
        catch (ArgumentException) { return false; }
        catch (PathTooLongException) { return false; }
        catch (NotSupportedException) { return false; }

        return File.Exists(candidate);
    }

    // The reuse walk keys on root type ids (`T:`), so a single symbol
    // contributes its doc id when it's a type, or its containing type's
    // doc id when it's a member. Empty result: the section is empty and
    // its heading is suppressed by `PackRenderer`.
    private static List<string> RootTypeIdsForSymbol(ISymbol symbol)
    {
        INamedTypeSymbol? type = symbol is INamedTypeSymbol named ? named : symbol.ContainingType;
        if (type is null)
        {
            return [];
        }

        string? id = type.GetDocumentationCommentId();
        return string.IsNullOrEmpty(id) ? [] : [id];
    }
}