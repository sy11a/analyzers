using System.Globalization;

namespace Sy11a.Arch.Tests;

/// <summary>
/// PR #1427: an exception thrown in a process-exit handler of the tool's own process - in the load child, coverage's exit hook
/// that cannot write its file in the read-only sandbox - reaches the tool's unhandled-exception hook on the finalizer thread
/// while the main thread waits for that thread in the runtime's shutdown. The tool ends with a non-zero exit and its report on
/// stderr instead of deadlocking. The throwing handler is planted in the real tool process (<c>dotnet Sy11a.Arch.dll</c>, the
/// plain build) through a startup hook (<c>DOTNET_STARTUP_HOOKS</c>) emitted at test time; the command itself
/// (<c>--help</c>) returns normally, so the throw comes only after Main has returned.
/// </summary>
public sealed class ExitHandlerShutdownTests : IDisposable
{
    // The tool prints its help and starts in a few seconds; on the base commit the process never ended at all.
    private static readonly TimeSpan _exitBound = TimeSpan.FromSeconds(60);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // On the base commit the hook called Environment.Exit on the finalizer thread, which waited for the shutdown that waited for
    // that thread: the run did not end within the bound.
    [Fact]
    public async Task AProcessExitHandlerThatThrowsAfterMainReturned_EndsTheToolNonZeroWithItsReportAsync()
    {
        string hook = _temp.Combine("hook", "ThrowingExitHook.dll");
        ThrowingExitHook.Emit(hook);
        Dictionary<string, string> environment = new(StringComparer.Ordinal) { ["DOTNET_STARTUP_HOOKS"] = hook };
        using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(Token);
        bound.CancelAfter(_exitBound);

        CommandRun? run = null;
        try
        {
            run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "--help"], _temp.Path, environment, bound.Token);
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested && !Token.IsCancellationRequested)
        {
            // CommandRunner killed the process tree; the assertion below names the hang.
        }

        Assert.True(run is not null, string.Create(CultureInfo.InvariantCulture, $"sy11a-arch did not end within {_exitBound.TotalSeconds} s after a process-exit handler threw: the shutdown deadlocked"));
        Assert.True(run.ExitCode is not 0, run.Describe());
        Assert.Contains("sy11a-arch: internal error: System.InvalidOperationException: " + ThrowingExitHook.Message, run.Error, StringComparison.Ordinal);
    }
}
