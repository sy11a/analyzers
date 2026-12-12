using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The load child's start refused before any child runs: the parent answers no result and a SY-SANDBOX failure, and writes
/// nothing into the run directory. Shared by the rows that hand the parent a load it must refuse.
/// </summary>
internal static class LoadChildRefusal
{
    public static async Task<LoadOutcome.Failed> RefusedAsync(LoadChildInvocation invocation, string run, CancellationToken cancellationToken)
    {
        LoadChildProcess.Ran ran = await LoadChildProcess.RunAsync(invocation, run, Path.Combine(run, "load-request.json"), cancellationToken);

        Assert.Null(ran.Result);
        LoadOutcome.Failed failure = LoadFailures.Under(LoadOutcome.SandboxRuleId, ran.Failure);
        Assert.Empty(Directory.EnumerateFileSystemEntries(run));
        return failure;
    }
}
