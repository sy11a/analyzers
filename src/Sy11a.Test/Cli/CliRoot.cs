using System.CommandLine;
using System.Globalization;
using Sy11a.Cli;

namespace Sy11a.Test.Cli;

internal static class CliRoot
{
    // The cap of the vacuity budget: a day of minutes. The budget is the time the vacuity step may
    // take, and a budget above the cap is a usage refusal (exit 2), not a run that waits for a day.
    // Internal, because the sweep of the leftovers derives its age from it (BaseTreeSweep.DefaultAge):
    // a run may last as long as the cap, so a leftover younger than the cap may still be in use.
    internal const int MaxVacuityTimeoutMinutes = 1440;

    public static RootCommand Build()
    {
        CliCommandSet commands = CliCommandSet.Build(new CliCommandSetText
        {
            RootDescription = "sy11a-test: test gate for the operator's .NET repositories",
            CheckDescription = "Build the target, run its xUnit v3 test projects, and report findings",
            FullDescription = "Build the whole solution and run every test project (default)",
            AffectedDescription = "Run only test projects affected by the working-tree changes (vs --base or origin/HEAD)",
            BaseDescription = "Git ref to diff against (with --affected); defaults to origin/HEAD",
            OutputDescription = "Path of the merged SARIF report",
            TargetName = "target",
            TargetDescription = "Solution/project file or directory; defaults to the current directory",
        });

        CliCheckCommand check = commands.Check;
        Option<string?> tiersOption = AddOption(check.Command, BuildTiersOption());
        Option<bool> noBuildOption = AddOption(check.Command, BuildNoBuildOption());
        Option<string?> parallelOption = AddOption(check.Command, BuildParallelOption());
        Option<bool> vacuityOption = AddOption(check.Command, BuildVacuityOption());
        Option<int?> vacuityTimeoutOption = AddOption(check.Command, BuildVacuityTimeoutOption());
        Option<string?> memoryThresholdOption = AddOption(check.Command, BuildMemoryThresholdOption());
        check.Command.SetAction(CheckAction(check, tiersOption, noBuildOption, parallelOption, vacuityOption, vacuityTimeoutOption, memoryThresholdOption));

        RootCommand root = commands.Root;
        root.Add(BuildMutateCommand());
        return root;
    }

    // The tool's own option, added to the check command and handed back:
    // the option is what the action reads the value from, so the add and
    // the read meet in one call. Every own option is wired this way, so
    // the set of them is one list.
    private static Option<T> AddOption<T>(Command command, Option<T> option)
    {
        command.Add(option);
        return option;
    }

    // The `--tiers` option (#1079): the tiers whose test projects run.
    // The selection stays as it is; the filter is applied at the run step.
    private static Option<string?> BuildTiersOption()
    {
        return new Option<string?>("--tiers")
        {
            Description = "Run only the test projects of these tiers (small, medium, large; comma separated); the other tiers are reported, not run",
        };
    }

    // The `--no-build` option (#1079): the caller guarantees the tree is
    // already built at this SHA, so the tool does not build it again.
    private static Option<bool> BuildNoBuildOption()
    {
        return new Option<bool>("--no-build")
        {
            Description = "Do not build the tree: the caller guarantees it is already built at this SHA",
        };
    }

    // The `--parallel` option (#1077): how many test projects run at once.
    // The default is one project at a time — the run without the option is
    // the run that always was.
    private static Option<string?> BuildParallelOption()
    {
        return new Option<string?>("--parallel")
        {
            Description = "How many test projects run at once (default 1)",
        };
    }

    // The `--vacuity` option (#1120, R-103): run the new and changed test
    // rows against the base commit's production code.
    private static Option<bool> BuildVacuityOption()
    {
        return new Option<bool>("--vacuity")
        {
            Description = "With --affected: run the new and changed test rows against the base commit's production code; a row that passes there too is SYT-VACUOUS",
        };
    }

    private static Option<int?> BuildVacuityTimeoutOption()
    {
        return new Option<int?>("--vacuity-timeout")
        {
            Description = "With --vacuity: minutes the vacuity step may take (default 10); what is left becomes SYT-VACUITY-UNRUN notes",
        };
    }

    // The `--memory-threshold` option (#1077): the free memory the large
    // tier waits for, in megabytes. It overrides every project's own
    // threshold (Sy11aTestMemoryMb) for the run. Without the option every
    // project waits on its own threshold.
    private static Option<string?> BuildMemoryThresholdOption()
    {
        return new Option<string?>("--memory-threshold")
        {
            Description = "Free memory the large tier waits for, in megabytes; it overrides every project's own Sy11aTestMemoryMb",
        };
    }

    // The vacuity usage rules (#1120): the step needs a base to run against,
    // and its budget means nothing without the step. The budget is capped:
    // a run of more than a day of minutes is a mistake, not a budget.
    internal static string? VacuityUsageError(CheckRunOptions options, bool affected)
    {
        if (options.Vacuity && !affected)
        {
            return "--vacuity needs --affected";
        }

        if (options.VacuityTimeout is not null && !options.Vacuity)
        {
            return "--vacuity-timeout needs --vacuity";
        }

        if (options.VacuityTimeout is <= 0)
        {
            return "--vacuity-timeout must be a positive number of minutes";
        }

        return options.VacuityTimeout > MaxVacuityTimeoutMinutes
            ? $"--vacuity-timeout must be at most {MaxVacuityTimeoutMinutes} minutes"
            : null;
    }

    // The `--tiers`, `--parallel` and `--memory-threshold` values: a usage
    // refusal (exit 2) names what is wrong. The memory threshold is read
    // from the parse result here (its value is what the refusal is
    // about); the other two the caller has already read.
    private static async Task<(int? Refusal, TestTierFilter? Tier, int Parallel, long? MemoryThresholdBytes)> ParseCheckOptionsAsync(
        string toolName, ParseResult parseResult, string? tiers, string? parallel, Option<string?> memoryThreshold)
    {
        // A tier name that is not a tier is a usage refusal (#1079): the
        // message names the valid tiers, so the caller does not have to
        // look them up.
        TestTierFilter? tierFilter = TestTierFilter.TryParse(tiers, out string? tierError);
        if (tierError is not null)
        {
            await Console.Error.WriteLineAsync($"{toolName}: {tierError}", CancellationToken.None).ConfigureAwait(false);
            return (2, null, 0, null);
        }

        // A `--parallel` value that is not a whole number of one or more is
        // a usage refusal (#1077), the same shape as the `--tiers` refusal.
        if (!TestParallelism.TryParse(parallel, out int parallelCount, out string? parallelError))
        {
            await Console.Error.WriteLineAsync($"{toolName}: {parallelError}", CancellationToken.None).ConfigureAwait(false);
            return (2, null, 0, null);
        }

        // The memory threshold of the run: the override the command line
        // gave, in bytes (null: the option was not given). It is parsed
        // once here and carried as it is: an override that was given wins
        // for every project, whatever the projects own thresholds say.
        string? givenThreshold = parseResult.GetValue(memoryThreshold);
        long? thresholdBytes = TestMemoryGuard.TryParseThresholdBytes(givenThreshold);
        if (givenThreshold is not null && thresholdBytes is null)
        {
            await Console.Error.WriteLineAsync($"{toolName}: --memory-threshold must be a whole number of megabytes of one or more; got '{givenThreshold}'", CancellationToken.None).ConfigureAwait(false);
            return (2, null, 0, null);
        }

        return (null, tierFilter, parallelCount, thresholdBytes);
    }

    // The action of the `check` command: the options it reads, the refusals
    // it makes and the run it starts, in one action of its own. The action
    // holds the whole body of the check (the refusals, the filters, the
    // advisory and the run), so it is no action that waits for one task and
    // returns it.
    private static Func<ParseResult, CancellationToken, Task<int>> CheckAction(
        CliCheckCommand check,
        Option<string?> tiersOption,
        Option<bool> noBuildOption,
        Option<string?> parallelOption,
        Option<bool> vacuityOption,
        Option<int?> vacuityTimeoutOption,
        Option<string?> memoryThresholdOption)
    {
        return async (parseResult, cancellationToken) =>
        {
            string? tiers = parseResult.GetValue(tiersOption);
            bool noBuild = parseResult.GetValue(noBuildOption);
            string? parallel = parseResult.GetValue(parallelOption);
            CheckRunOptions parsed = new(Tiers: null, noBuild, Vacuity: parseResult.GetValue(vacuityOption), VacuityTimeout: parseResult.GetValue(vacuityTimeoutOption));

            CliCheckValues values = check.Read(parseResult);

            int? combined = await values.RefuseCombinedFlagsAsync(check.ToolName).ConfigureAwait(false);

            // `--base needs --affected` is this root's own rule: sy11a-test
            // has no --changed/--workspace pair, so the profile-mode
            // validation the arch and lint roots share never runs here.
            if (values.BaseRef is not null && !values.Affected)
            {
                await Console.Error.WriteLineAsync($"{check.ToolName}: --base needs --affected", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            (int? filterRefusal, TestTierFilter? tierFilter, int parallelCount, long? thresholdBytes) = await ParseCheckOptionsAsync(check.ToolName, parseResult, tiers, parallel, memoryThresholdOption).ConfigureAwait(false);
            if (filterRefusal is int filterRefused)
            {
                return filterRefused;
            }

            if (VacuityUsageError(parsed, values.Affected) is { } vacuityError)
            {
                await Console.Error.WriteLineAsync($"{check.ToolName}: {vacuityError}", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            // A refusal of the flag combination ends the run before it starts:
            // there is no run to advise about.
            if (combined is int refused)
            {
                return refused;
            }

            CheckRunOptions options = parsed with { Tiers = tierFilter, Parallel = parallelCount, MemoryThresholdOverride = thresholdBytes };

            // #995 item 3: the accepted limit of a root run is printed before
            // the run starts: a notice, never a refusal - the exit code and the
            // verdict of the report are the ones the run would have had without
            // it. The rule, the words and the line's shape live in the gate
            // (Sy11a.Gate.RootUserAdvisory); this is the test tool's own line on
            // the test tool's own surface, and the gate's own line is asked for
            // directly - the test tool holds no copy of it.
            if (Sy11a.Gate.RootUserAdvisory.CurrentLine(check.ToolName) is { } advisoryLine)
            {
                await Console.Error.WriteLineAsync(advisoryLine, cancellationToken).ConfigureAwait(false);
            }

            return await CheckCommand.RunAsync(values.Target, values.Output, values.Affected, values.BaseRef, options, cancellationToken).ConfigureAwait(false);
        };
    }

    private static Command BuildMutateCommand()
    {
        Option<bool> affected = new("--affected")
        {
            Description = "Mutate only the production lines affected by the working-tree changes (vs --base or origin/HEAD)",
        };
        Option<bool> full = new("--full")
        {
            Description = "Mutate the whole solution: every small/medium test project, every production project it references",
        };
        Option<string?> baseRef = new("--base")
        {
            Description = "Git ref to diff against (with --affected); defaults to origin/HEAD",
        };
        Option<string?> shard = new("--shard")
        {
            Description = "With --full: mutate only shard <i>/<n> of the test/production pairs (stable order; the nightly rotates shards)",
        };
        Option<string?> timeBudget = TimeBudgetOption();
        Option<string?> output = MutateOutputOption();
        Argument<string?> target = new("target")
        {
            Description = "Solution file; defaults to the current directory",
            Arity = ArgumentArity.ZeroOrOne,
        };

        Command command = new("mutate",
            "Run Stryker against the small/medium test projects: --affected restricts to the change, --full runs the whole solution; writes JSON to a file and Markdown to stdout")
        {
            affected,
            full,
            baseRef,
            shard,
            timeBudget,
            output,
            target,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            bool isAffected = parseResult.GetValue(affected);
            bool isFull = parseResult.GetValue(full);
            string? baseArg = parseResult.GetValue(baseRef);
            string? shardArg = parseResult.GetValue(shard);
            string? budgetArg = parseResult.GetValue(timeBudget);
            (int? validationExit, MutateShard? parsedShard, TimeSpan? parsedBudget) =
                await ValidateMutateOptionsAsync(isAffected, isFull, baseArg, shardArg, budgetArg).ConfigureAwait(false);

            return validationExit ?? await MutateDispatcher.RunAsync(
                parseResult.GetValue(target),
                parseResult.GetValue(output),
                isAffected,
                baseArg,
                parsedShard,
                parsedBudget,
                cancellationToken).ConfigureAwait(false);
        });

        return command;
    }

    private static Option<string?> TimeBudgetOption()
    {
        return new("--time-budget")
        {
            Description = "With --full: a session time budget in whole minutes; no pair starts once it is spent, the rest are skipped and the JSON is still written",
        };
    }

    private static Option<string?> MutateOutputOption()
    {
        return new("--output", "-o")
        {
            Description = "Path of the JSON report; defaults to artifacts/sy11a-test/mutate.json under the repository root",
        };
    }

    // The `mutate` option contract (R-090, R-093, #569): exactly one of
    // `--affected` or `--full` is required; `--base` is only valid
    // with `--affected`; `--shard` and `--time-budget` are only valid with
    // `--full`; the shard must parse as `<i>/<n>` with `1 <= i <= n`, the
    // budget as a whole number of minutes of one or more. Returns the exit
    // code (always 2) on a violation, or null to let
    // `MutateDispatcher` run; the parsed `MutateShard` and budget are
    // forwarded when present so they are rejected up front and never reach
    // the `--affected` path.
    private static async Task<(int? Exit, MutateShard? Shard, TimeSpan? Budget)> ValidateMutateOptionsAsync(
        bool isAffected,
        bool isFull,
        string? baseArg,
        string? shardArg,
        string? budgetArg)
    {
        string? usage = UsageProblem(isAffected, isFull, baseArg, shardArg, budgetArg);
        if (usage is not null)
        {
            return await MutateUsageErrorAsync(usage).ConfigureAwait(false);
        }

        MutateShard? parsed = null;
        if (shardArg is not null && !MutateShard.TryParse(shardArg, out parsed))
        {
            return await MutateUsageErrorAsync(
                $"--shard must be <i>/<n> with 1 <= i <= n, got '{shardArg}'").ConfigureAwait(false);
        }

        TimeSpan? budget = null;
        if (budgetArg is not null)
        {
            if (!int.TryParse(budgetArg, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) || minutes < 1)
            {
                return await MutateUsageErrorAsync(
                    $"--time-budget must be a whole number of minutes, one or more, got '{budgetArg}'").ConfigureAwait(false);
            }

            budget = TimeSpan.FromMinutes(minutes);
        }

        return (null, parsed, budget);
    }

    // The option-combination problem of a `mutate` call, or null.
    private static string? UsageProblem(bool isAffected, bool isFull, string? baseArg, string? shardArg, string? budgetArg)
    {
        if (isFull && isAffected)
        {
            return "--affected and --full cannot be combined";
        }

        if (!isFull && !isAffected)
        {
            return "one of --affected or --full is required";
        }

        if (baseArg is not null && !isAffected)
        {
            return "--base needs --affected";
        }

        if (shardArg is not null && !isFull)
        {
            return "--shard needs --full";
        }

        return budgetArg is not null && !isFull ? "--time-budget needs --full" : null;
    }

    // The mutate usage-error exit: the message on stderr, exit code 2, no shard, no budget.
    private static async Task<(int? Exit, MutateShard? Shard, TimeSpan? Budget)> MutateUsageErrorAsync(string message)
    {
        await Console.Error.WriteLineAsync($"sy11a-test: {message}", CancellationToken.None).ConfigureAwait(false);
        return (2, null, null);
    }
}
