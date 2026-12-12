using System.Runtime.Versioning;
using Sy11a.Gate.Affected;
using Sy11a.Gate.ProcessTests;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The start sites that run a dotnet which may have been written a moment ago retry an ETXTBSY start (errno 26) like the build
/// runner does. Each row holds the fake dotnet open for writing on the test thread and calls the site without awaiting it:
/// a site runs synchronously up to its first start attempt (and ProcessStartRetry awaits nothing before its first delay), so
/// that attempt has failed with a real ETXTBSY by the time the call returns. The writer is released after that, so the retry
/// succeeds, and no timer decides which attempt sees the busy file. The fake is a shell script, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class StartSitesTextFileBusyTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-busy-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // A `dotnet` script that stays open for writing until the returned stream is disposed.
    private FileStream BusyDotnet(string body, out string path) => BusyExecutable.Create(_directory, "dotnet", body, out path);

    [Fact]
    public async Task TrustRoots_RetriesABusyStartAndReadsTheAnswerAsync()
    {
        await using FileStream writer = BusyDotnet("echo answer", out string dotnet);

        Task<string[]> run = TrustRoots.RunDotnetAsync(_directory, unsetEnv: null, dotnet, TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        Assert.Equal(["answer"], await run);
    }

    [Fact]
    public async Task NuGetSignatureVerify_RetriesABusyStartAsync()
    {
        await using FileStream writer = BusyDotnet("exit 0", out string dotnet);

        Task<NuGetSignatureVerify.VerifyOutcome> run = NuGetSignatureVerify.RunAsync(_directory, dotnet, "a.nupkg", "nuget.config", TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        Assert.True((await run).Succeeded);
    }

    [Fact]
    public async Task NuGetSignatureVerify_ACancellationDuringTheRetryDelay_IsTheTimeoutVerdictAsync()
    {
        string marker = Path.Combine(_directory, "child-ran");
        await using FileStream writer = BusyDotnet($": > '{marker}'\nexit 0", out string dotnet);
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        // The first attempt fails with ETXTBSY (the writer is open) and the delay that follows is canceled already.
        NuGetSignatureVerify.VerifyOutcome outcome = await NuGetSignatureVerify.RunAsync(_directory, dotnet, "a.nupkg", "nuget.config", cancellation.Token);

        Assert.True(outcome.TimedOut);
        Assert.False(outcome.GateFailure);
        Assert.False(File.Exists(marker), "the canceled run started the dotnet child");
    }

    [Fact]
    public async Task ProjectGraphReader_RetriesABusyStartAndReportsTheChildsExitNotACouldNotStartAsync()
    {
        await using FileStream writer = BusyDotnet("exit 7", out string dotnet);

        Task<ProjectGraph> run = ProjectGraphReader.RunAsync(
            Path.Combine(_directory, "App.csproj"),
            Path.Combine(_directory, "run"),
            Path.Combine(_directory, "lint.targets"),
            _directory,
            dotnet,
            TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        string? message = null;
        try
        {
            _ = await run;
        }
        catch (AffectedException ex)
        {
            message = ex.Message;
        }

        Assert.NotNull(message);
        Assert.Contains("dotnet msbuild failed (exit 7)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MsBuildResolversProbe_RetriesABusyStartAndReadsTheAnswerAsync()
    {
        await using FileStream writer = BusyDotnet("echo 17.14.0", out string dotnet);

        Task<MsBuildResolver.ProcessProbeOutcome> run = MsBuildResolver.DefaultProcessProbe(dotnet, [], _directory, TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        MsBuildResolver.ProcessProbeOutcome outcome = await run;
        Assert.Equal(0, outcome.ExitCode);
        Assert.Equal("17.14.0", outcome.StandardOutput.Trim());
    }
}
