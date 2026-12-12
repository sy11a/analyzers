using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Cli;

// The `sy11a-test mutate` dispatcher (case 0002 M4, T42 / T45; R-090, R-093).
// `mutate` never runs `check` (R-092); the orchestrator calls `check` first
// and `mutate` after. `CliRoot` already validated that exactly one of
// `--affected` or `--full` is given; `affected: true` is `--affected`,
// `affected: false` is `--full`.
internal static class MutateDispatcher
{
    public static async Task<int> RunAsync(
        string? target,
        string? output,
        bool affected,
        string? baseRefOverride,
        MutateShard? shard,
        TimeSpan? timeBudget,
        CancellationToken cancellationToken)
    {
        if (await CliTargetRoot.ResolveEntryAsync(target, "sy11a-test", Console.Error).ConfigureAwait(false) is not { } entry)
        {
            return 2;
        }

        string dotnetPath = DotnetHost.Resolve();

        // #1369 S4-1b: the run owns its temp root and its sandbox decision
        // (TestRunScope); a temp root the gate refuses is the SYT-PREFLIGHT
        // line (exit 2).
        using TestRunScope run = TestRunScope.Start(entry.RepositoryRoot);
        if (run.Refusal is { } refusal)
        {
            await Console.Error.WriteLineAsync($"sy11a-test: SYT-PREFLIGHT: {refusal}", CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        if (affected)
        {
            return await MutateCommand.RunAffectedAsync(
                entry.TargetFullPath, run.TempRoot, output, entry.RepositoryRoot,
                baseRefOverride, entry.WorkingDirectory, run.Sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
        }

        return await MutateFullCommand.RunAsync(
            entry.TargetFullPath, run.TempRoot, output, entry.RepositoryRoot,
            entry.WorkingDirectory, run.Sandbox, dotnetPath, shard, timeBudget, cancellationToken).ConfigureAwait(false);
    }
}
