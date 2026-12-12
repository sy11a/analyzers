using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S4-2b (F4): a FIFO a sandboxed step left in its output folder is a refusal of <see cref="ToolRunOutput.CopyBack"/>,
/// judged by lstat and never opened (a copy would block on it): the call returns, nothing is copied, and the host directory
/// is reset to an empty one. The FIFO is made by mkfifo, a process, so the row lives here beside the other kind rows of the
/// gate (ToolPlanFixture.MakeFifoAsync); the link and folder rows are small (Sy11a.Gate.Tests ToolRunOutputTests). Unix
/// only. Vacuity: on 9033bcc4f ToolRunOutput does not exist (the class does not compile).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ToolRunOutputFifoTests : IDisposable
{
    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-run-output-fifo-").FullName);

    public void Dispose() => PlantedGit.RemoveQuietly(_root);

    [Fact]
    public async Task CopyBack_AFifoInTheOutput_IsRefusedWithoutOpeningIt_AndNothingIsCopiedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a FIFO is a Unix file kind");
        string source = Directory.CreateDirectory(Path.Combine(_root, "run", "build")).FullName;
        string host = Path.Combine(_root, "host", "build");
        await File.WriteAllTextAsync(Path.Combine(source, "evidence-001.json"), "{}", TestContext.Current.CancellationToken);
        _ = Directory.CreateDirectory(host);
        await File.WriteAllTextAsync(Path.Combine(host, "evidence-000.json"), "{}", TestContext.Current.CancellationToken);
        string fifo = Path.Combine(source, "evidence-002.json");
        await ToolPlanFixture.MakeFifoAsync(fifo, TestContext.Current.CancellationToken);

        string? refusal = await Task.Run(() => ToolRunOutput.CopyBack(source, host, "the build"), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System, TestContext.Current.CancellationToken);

        Assert.Equal(
            $"the build wrote a link or a folder into its output: {fifo} is a FIFO; the host copies back regular files only (decision 0009, #1369)",
            refusal,
            StringComparer.Ordinal);
        Assert.True(Directory.Exists(host), "the host directory was not reset");
        Assert.Empty(Directory.EnumerateFileSystemEntries(host));
    }
}
