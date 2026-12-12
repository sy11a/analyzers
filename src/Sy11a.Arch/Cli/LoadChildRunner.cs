using System.Security.Cryptography;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The parent's side of the sandboxed workspace load (#1369 S2b, plan
// sections 1.3 and 3), after the restores: the project files each target's
// solution lists, read by the parent itself BEFORE the child runs (the
// child may rewrite the repository, so the completeness check must not
// read the solution after it); a new run directory holding the request
// and, after the child, its results; the child (LoadChildProcess), with
// the parent's warm-up of the rebuild meanwhile (RebuildWarmup); then
// the read of each result as hostile input and the rebuild of each Solution
// (LoadChildResults). Every refusal fails the load with exit 2; none is
// retried, and none is answered by a load on the host.
internal static class LoadChildRunner
{
    private const string RunDirectoryPrefix = "sy11a-arch-load-";

    private const string RequestFileName = "load-request.json";

    public static async Task<LoadBatchOutcome> RunAsync(LoadChildInvocation invocation, CancellationToken cancellationToken)
    {
        List<IReadOnlyList<string>> expected = [];
        try
        {
            foreach (string entryFile in invocation.EntryFiles)
            {
                expected.Add(await PhaseTiming.TimeAsync(LoadPhases.ProjectFiles, async () => await SolutionProjectFiles.ListAsync(entryFile, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false));
            }
        }
        catch (LoadResultRefusedException ex)
        {
            return LoadBatchOutcome.Of(new LoadOutcome.Failed(ex.Message, ex.RuleId));
        }

        DirectoryInfo runDirectory;
        try
        {
            runDirectory = ToolSandboxPlan.CreateRunDirectory(RunDirectoryPrefix);
        }
        catch (BuildSandboxException ex)
        {
            return LoadBatchOutcome.Of(LoadChildProcess.SandboxFailure(ex.Message));
        }

        try
        {
            return await RunInAsync(invocation, runDirectory.FullName, expected, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PhaseTiming.Time(LoadPhases.Cleanup, () => ToolRunDirectories.Delete(runDirectory));
        }
    }

    private static async Task<LoadBatchOutcome> RunInAsync(LoadChildInvocation invocation, string runDirectory, List<IReadOnlyList<string>> expected, CancellationToken cancellationToken)
    {
        LoadRequest request = new(
            LoadRequest.CurrentSchema,
            invocation.GlobalProperties,
            [.. invocation.EntryFiles.Select((entryFile, index) => new LoadRequestTarget(entryFile, Path.Combine(runDirectory, $"load-result-{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}.json"), Convert.ToHexString(RandomNumberGenerator.GetBytes(16))))]);
        string requestPath = Path.Combine(runDirectory, RequestFileName);
        try
        {
            LoadRequestFile.Write(request, requestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return LoadBatchOutcome.Of(LoadChildProcess.SandboxFailure($"the load request {requestPath} cannot be written: {ex.Message}"));
        }

        LoadChildProcess.Ran ran = await RunChildWithWarmupAsync(invocation, runDirectory, requestPath, cancellationToken).ConfigureAwait(false);
        return ran.Failure is not null
            ? LoadBatchOutcome.Of(ran.Failure)
            : await LoadChildResults.ReadAsync(invocation, request, expected, runDirectory, ran.Result!, cancellationToken).ConfigureAwait(false);
    }

    // The rebuild's warm-up runs while the parent waits on the child; it is
    // done before any result is read. It is performance only and never fails
    // the gate (#1369 review minor 3): on every path - an answer, a refused
    // child, any exception out of the child's run - the finally awaits it,
    // cancelled first unless the child answered (its result is then rebuilt,
    // so the warm-up runs to its end), and its own failure is observed and
    // dropped, so no warm-up task is left running or unobserved.
    private static async Task<LoadChildProcess.Ran> RunChildWithWarmupAsync(LoadChildInvocation invocation, string runDirectory, string requestPath, CancellationToken cancellationToken)
    {
        using CancellationTokenSource warmupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken warmupToken = warmupCancellation.Token;
        Task warmup = Task.Run(async () => await PhaseTiming.TimeAsync(LoadPhases.Warmup, async () => await RebuildWarmup.RunAsync(warmupToken).ConfigureAwait(false)).ConfigureAwait(false), warmupToken);
        LoadChildProcess.Ran? ran = null;
        try
        {
            ran = await LoadChildProcess.RunAsync(invocation, runDirectory, requestPath, cancellationToken).ConfigureAwait(false);
            return ran;
        }
        finally
        {
            if (ran is not { Failure: null })
            {
                await warmupCancellation.CancelAsync().ConfigureAwait(false);
            }

            await warmup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _ = warmup.Exception;
        }
    }
}
