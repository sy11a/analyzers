using System.Diagnostics;
using System.Runtime.Versioning;
using Sy11a.Gate.ProcessTests;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The test tool's preflight probe and its NuGet packages resolve retry an ETXTBSY start through the shared
/// ProcessStartRetry (#1222). Each row holds a fake program open for writing (<see cref="BusyExecutable"/>), calls the site
/// without awaiting it, so its first start attempt fails with a real ETXTBSY, and then releases the file; the retry reads
/// the fake's answer. Unix only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class TestStartSitesTextFileBusyTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-test-busy-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task ThePreflightProbe_RetriesABusyStartAndAnswersItsExitAsync()
    {
        await using FileStream writer = BusyExecutable.Create(_directory, "probe", "exit 0", out string probe);
        ProcessStartInfo startInfo = new(probe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        Task<bool> run = PreflightChecks.ProbeSucceedsAsync(startInfo, PreflightChecks.ProbeTimeout, Token);
        await writer.DisposeAsync();

        Assert.True(await run, "a busy start of the probe answered as a probe that failed");
    }

    [Fact]
    public async Task ThePackagesResolve_RetriesABusyStartAndReadsTheFolderAsync()
    {
        await using FileStream writer = BusyExecutable.Create(_directory, "dotnet", "echo 'global-packages: /resolved/packages/'", out string dotnet);

        Task<string?> run = HostPackagesRoot.ResolveAsync(dotnet, Token);
        await writer.DisposeAsync();

        Assert.Equal("/resolved/packages/", await run);
    }
}
