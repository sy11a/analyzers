using System.CommandLine;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// `sy11a-arch rules <namespace> [--target ...]` (case 0005 R-005).
//
// The on-demand query: which manifest rules and layer denies apply to
// `<namespace>`. Section 1 ("Rules") only, no budget, same format as
// the pack.
//
// An invalid namespace (one that parses as a pattern with a `*` segment
// or fails `NamespacePattern.TryParse`) is exit 2 with the hint line.
//
// Profile mode (case 0006, R-050): `--workspace <ws>`
// loads the workspace through `ArchCommandTarget` (gate.json, refusal
// when the workspace is inside the repository), and the rendered header
// carries the ` | profile` part. `--workspace` together with `--target`
// is exit 2. The rules query has no debt or metric items, so no other
// profile-only behaviour applies.
internal static class RulesCommand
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

        Argument<string> ns = new("namespace")
        {
            Description = "The fully-qualified namespace to look up",
            Arity = ArgumentArity.ExactlyOne,
        };

        Command command = new("rules", "Print the rules that apply to a namespace (case 0005 R-005)")
        {
            target,
            workspace,
            ns,
        };

        command.SetAction(CreateAction(target, ns, workspace));

        return command;
    }

    // The action of the command: the option values are read here and the
    // rules query runs in the same lambda, so the command has one async
    // entry point with work after its awaits.
    private static Func<ParseResult, CancellationToken, Task<int>> CreateAction(
        Option<string?> target,
        Argument<string> ns,
        Option<string?> workspace)
    {
        return async (parseResult, cancellationToken) =>
        {
            string? targetValue = parseResult.GetValue(target);
            string nsValue = parseResult.GetValue(ns) ?? string.Empty;
            string? workspaceValue = parseResult.GetValue(workspace);

            if (string.IsNullOrWhiteSpace(nsValue))
            {
                await Console.Error.WriteLineAsync("sy11a-arch: rules needs a namespace argument", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            if (!TouchedSetBuilder.IsPlainNamespace(nsValue))
            {
                await Console.Error.WriteLineAsync($"sy11a-arch: invalid namespace: {nsValue}", cancellationToken).ConfigureAwait(false);
                await Console.Error.WriteLineAsync("hint: give a fully-qualified namespace without wildcards; `similar` and `refs` accept patterns later", cancellationToken).ConfigureAwait(false);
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
            TouchedNamespace touched = new(nsValue);
            TouchedSet set = new([], [touched]);
            RuleEngine engine = new(ready.Manifest);
            string output = PackOutput.BuildForRules(set, ready.Manifest, engine, context.Profile);
            Console.Write(output);
            return 0;
        };
    }
}