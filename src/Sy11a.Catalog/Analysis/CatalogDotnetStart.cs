using System.Diagnostics;
using Sy11a.Gate;

namespace Sy11a.Catalog.Analysis;

// The audit build's one `dotnet build` child: started through the shared busy-file retry (ProcessStartRetry, #1222 —
// tries an ETXTBSY start again a bounded number of times, each attempt a fresh Process), both pipes read while it runs,
// the tree killed on a cancellation. It lives in the analysis layer because the CLI layer may not name Sy11a.Gate
// (architecture.yaml's CatalogCli rule).
internal static class CatalogDotnetStart
{
    // One `dotnet build` child: started, both pipes read while it runs, the
    // tree killed on a cancellation. Internal: the busy-file rows start it
    // with a fake dotnet.
    internal static async Task<(int exit, string stdout, string stderr)> RunAsync(
        ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        // The shared busy-file retry (#1222): an ETXTBSY start is tried again a bounded number of times.
        using Process process = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Failed to start `dotnet build`.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ProcessCleanup.KillTree(process);
            throw;
        }
        return (process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}
