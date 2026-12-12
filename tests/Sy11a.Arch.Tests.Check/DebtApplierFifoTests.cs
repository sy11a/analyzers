using System.ComponentModel;
using System.Diagnostics;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// #1220 item 10: <c>debt</c> re-reads architecture.yaml before it splices the new block in. A FIFO planted at that name
/// used to block the read (an open by path waits for a writer) before any refusal; the link-safe read refuses it by its
/// kind without opening it. The FIFO is made by mkfifo (a process start), so the row is not a small one; Linux only.
/// </summary>
public sealed class DebtApplierFifoTests
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(60);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AManifestThatIsAFifo_FailsWithoutBlockingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The FIFO row needs Linux's mkfifo.");
        using TempDirectory directory = new();
        string manifest = directory.Combine("architecture.yaml");
        await MakeFifoAsync(manifest);
        DebtExecution execution = new([], new DebtReport(added: [], wouldAdd: [], regressed: [], reduced: [], paid: [], paidNotApplicable: [], notMeasured: []));

        // Task.Run: an open that blocks would block the caller before the first await, so the bound must sit outside it.
        DebtApplyOutcome outcome = await Task.Run(
            async () => await DebtApplier.ApplyAndValidateAsync(manifest, new Dictionary<string, LoadedProject>(StringComparer.Ordinal), new Dictionary<string, LoadedSolution>(StringComparer.Ordinal), execution, Token, directory.Path),
            Token).WaitAsync(_bound, TimeProvider.System, Token);

        _ = Assert.IsType<DebtApplyOutcome.Failed>(outcome);
    }

    private static async Task MakeFifoAsync(string path)
    {
        ProcessStartInfo startInfo = new("mkfifo") { UseShellExecute = false, RedirectStandardError = true };
        startInfo.ArgumentList.Add(path);
        try
        {
            using Process process = Process.Start(startInfo)!;
            string error = await process.StandardError.ReadToEndAsync(Token);
            await process.WaitForExitAsync(Token);
            Assert.SkipWhen(process.ExitCode is not 0, "mkfifo failed: " + error);
        }
        catch (Win32Exception ex)
        {
            Assert.Skip("mkfifo is not available: " + ex.Message);
        }
    }
}
