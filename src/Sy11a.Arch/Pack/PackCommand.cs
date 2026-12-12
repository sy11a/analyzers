using System.CommandLine;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// `sy11a-arch pack <file|namespace>... [--target <solution|project|dir>]`
// and `sy11a-arch pack --diff [--base <ref>] [--target <solution|project|dir>]`
// (case 0005 R-001, R-004, R-005).
//
// The worker arm loads the solution like `check`: load failure -> SY-LOAD
// (exit 2); missing or invalid manifest -> SY-MANIFEST (exit 2);
// `SY-POLICYVERSION` mismatch -> exit 2. Builds the touched set from the
// arguments (a file path that is a Document of the loaded solution, or a
// parseable namespace without a `*` segment for a file that does not exist
// yet), then renders sections 1 ("Rules"), 2 ("Debt"), 3 ("Reuse"), 4
// ("Metrics"), 5 ("Change coupling") and 6 ("Structure") within
// `PackPolicy.BudgetTokens` and prints the result to stdout. Section 3 is
// built in P3. Writes no file. Exit 0 on success.
//
// The diff arm (case 0005 P4, R-004) builds the review pack instead:
// resolves the change set the way `check --affected` does, filters to the
// touched `.cs` documents, runs jscpd once for the advisory clone list,
// runs the D21 structural walk, and renders sections 1 ("Rules"), 2
// ("Debt"), 3 ("Advisory") and 4 ("Catalog suggestions"). No metrics,
// coupling or structure; no file of any kind is written; the header line
// records ` | diff <base ref> <base sha, first 12 characters>`. With no
// changed `.cs` file in the solution the output is the header line plus a
// single `- no changed C# files in the solution` line and no jscpd run.
//
// The solution is loaded with `gatherUses: true` so the worker section 6
// can compute Ca/Ce/I/D over the touched projects. `rules` keeps
// `gatherUses: false`, because it renders section 1 only.
//
// The positional argument arity is `ZeroOrMore` so the parser lets
// `pack --diff` through without positional arguments (the diff arm
// forbids any). For the worker arm, a validator on the `pack` command
// emits the standard "Required argument missing for command: 'pack'."
// parse error when `--diff` is absent and no positional argument was
// given; that goes back through System.CommandLine's `ParseErrorAction`,
// which prints the `pack` usage help on stdout (the master behaviour).
//
// Profile mode (case 0006, R-050 to R-062):
// `--workspace <ws>` loads the workspace through `ArchCommandTarget`,
// rejects the run when the workspace is inside the repository or when
// `gate.json` is missing or unreadable (R-001, R-004), and reads the
// manifest from `<ws>/architecture.yaml`. `--workspace` together with
// `--target` is exit 2 (`ProfileWorkspaceMessages`). File arguments
// keep resolving against the current directory (R-001). With
// `--workspace`, the header carries the ` | profile` part, the Debt
// section drops its `metric_debt` items (R-061), and the Metrics
// section appends ` (report only)` to the non-cyclomatic keys (R-062).
// `pack --diff --workspace` resolves the change set from
// `profile.Settings.Repository` (R-001).
internal static class PackCommand
{
    public static Command BuildCommand()
    {
        Option<string?> target = new("--target")
        {
            Description = "Solution, project file or directory to load; defaults to the current directory",
            Arity = ArgumentArity.ZeroOrOne,
        };

        Option<bool> diff = new("--diff")
        {
            Description = "Build the review pack from the diff against the base (case 0005 R-004). Takes no file arguments.",
        };

        Option<string?> baseRef = new("--base")
        {
            Description = "Git ref to diff against (with --diff); defaults to origin/HEAD",
        };

        Option<string?> workspace = new("--workspace")
        {
            Description = "Profile-mode workspace directory: holds gate.json and architecture.yaml (case 0006 R-050)",
        };

        Argument<string[]> arguments = new("argument")
        {
            Description = "A `.cs` path of the solution, or the target namespace of a new file",
            Arity = ArgumentArity.ZeroOrMore,
        };

        Command command = new("pack", "Print the worker context pack or the review pack from the diff (case 0005 R-001, R-004)")
        {
            target,
            diff,
            baseRef,
            workspace,
            arguments,
        };

        command.Validators.Add(r =>
        {
            if (r.GetValue(diff) || (r.GetValue(arguments) ?? (string[])[]).Length > 0)
            {
                return;
            }

            r.AddError("Required argument missing for command: 'pack'.");
        });

        command.SetAction(CreateAction(target, diff, baseRef, workspace, arguments));

        return command;
    }

    // The action of the command: the option values are read here and the
    // pack runs in the same lambda, so the command has one async entry
    // point with work after its awaits.
    private static Func<ParseResult, CancellationToken, Task<int>> CreateAction(
        Option<string?> target,
        Option<bool> diff,
        Option<string?> baseRef,
        Option<string?> workspace,
        Argument<string[]> arguments)
    {
        return async (parseResult, cancellationToken) =>
        {
            string? targetValue = parseResult.GetValue(target);
            bool diffValue = parseResult.GetValue(diff);
            string? baseRefValue = parseResult.GetValue(baseRef);
            string? workspaceValue = parseResult.GetValue(workspace);
            string[] argumentValues = parseResult.GetValue(arguments) ?? (string[])[];

            int? validation = await ValidateOptionsAsync(diffValue, baseRefValue, argumentValues).ConfigureAwait(false);
            if (validation is not null)
            {
                return validation.Value;
            }

            ArchLoadedContext? context = await ArchCommandTarget.ResolveAsync(targetValue, workspaceValue, gatherUses: true, cancellationToken).ConfigureAwait(false);
            if (context is null)
            {
                return 2;
            }

            if (context.Result is LoadCommandResult.Failed failedLoad)
            {
                await Console.Error.WriteLineAsync(failedLoad.Message, cancellationToken).ConfigureAwait(false);
                return failedLoad.ExitCode;
            }

            LoadCommandResult.Ready ready = (LoadCommandResult.Ready)context.Result;

            if (diffValue)
            {
                return await PackDiff.RunAsync(ready, context.RepositoryRoot, baseRefValue, context.Profile, cancellationToken).ConfigureAwait(false);
            }

            BuildOutcome outcome = await TouchedSetBuilder.BuildAsync(
                ready.Loaded.Solution,
                context.RepositoryRoot,
                context.WorkingDirectory,
                argumentValues,
                cancellationToken).ConfigureAwait(false);
            if (outcome is BuildOutcome.Failure)
            {
                return await QueryHelpers.PrintBuildFailureAsync(outcome).ConfigureAwait(false);
            }

            BuildOutcome.Ok ok = (BuildOutcome.Ok)outcome;
            RuleEngine engine = new(ready.Manifest);
            string output = await PackOutput.BuildForPackAsync(ok.Set, ready.Manifest, engine, ready.Loaded, context.RepositoryRoot, PackPolicy.BudgetTokens, context.Profile, cancellationToken).ConfigureAwait(false);
            Console.Write(output);
            return 0;
        };
    }

    // The `--diff` and `--base` option pair: `--base` is only meaningful
    // with `--diff`, and the diff arm forbids any positional argument.
    // Each path returns the exit code; a `null` result means "no
    // validation error, continue".
    private static async Task<int?> ValidateOptionsAsync(bool diff, string? baseRef, IReadOnlyList<string> arguments)
    {
        int? worker = await ValidateWorkerArgumentsAsync(diff, arguments).ConfigureAwait(false);
        return worker ?? await ValidateDiffOptionsAsync(diff, baseRef, arguments).ConfigureAwait(false);
    }

    // `--base` is only valid with `--diff`. `--diff` together with any
    // positional argument is a usage error. The hint wording mirrors
    // `check`'s "--base needs --affected".
    private static async Task<int?> ValidateDiffOptionsAsync(bool diff, string? baseRef, IReadOnlyList<string> arguments)
    {
        if (baseRef is not null && !diff)
        {
            await WriteUsageErrorAsync("sy11a-arch: --base needs --diff", "hint: pass --base together with --diff").ConfigureAwait(false);
            return 2;
        }

        // `!diff || arguments.Count == 0`: the success case, return `null`
        // so `RunAsync` proceeds. The worker arm with arguments has its
        // own check above; the diff arm forbids any positional argument
        // below.
        if (!diff || arguments.Count is 0)
        {
            return null;
        }

        await WriteUsageErrorAsync("sy11a-arch: --diff takes no files", "hint: drop the file or namespace arguments").ConfigureAwait(false);
        return 2;
    }

    // The worker arm's blank-argument check. The diff arm has its own
    // checks in `ValidateDiffOptionsAsync`, so a `diff` call returns
    // `null` immediately. The empty-arguments case is rejected by the
    // `pack` command's validator (so System.CommandLine's `ParseErrorAction`
    // prints the usage help master printed), not here. Every argument
    // must be non-blank.
    private static async Task<int?> ValidateWorkerArgumentsAsync(bool diff, IReadOnlyList<string> arguments)
    {
        if (diff)
        {
            return null;
        }

        foreach (string argument in arguments)
        {
            if (string.IsNullOrWhiteSpace(argument))
            {
                await Console.Error.WriteLineAsync($"sy11a-arch: not a file or namespace: {argument}", CancellationToken.None).ConfigureAwait(false);
                await Console.Error.WriteLineAsync("hint: give an existing .cs path of the solution, or the target namespace of a new file", CancellationToken.None).ConfigureAwait(false);
                return 2;
            }
        }

        return null;
    }

    // The two-line usage-error shape: the message and the hint on
    // their own lines. Returns `Task` so the call site stays the one
    // that returns the exit code, and the body is flat (no nested
    // `if`/`return` block).
    private static async Task WriteUsageErrorAsync(string message, string hint)
    {
        await Console.Error.WriteLineAsync(message, CancellationToken.None).ConfigureAwait(false);
        await Console.Error.WriteLineAsync(hint, CancellationToken.None).ConfigureAwait(false);
    }
}
