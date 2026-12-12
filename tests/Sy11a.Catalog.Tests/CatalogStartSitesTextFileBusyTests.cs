using System.Runtime.Versioning;
using Sy11a.Catalog.Analysis;
using Sy11a.Catalog.Cli;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The catalog's dotnet starts retry an ETXTBSY start through the shared ProcessStartRetry (#1222): both starts of the
/// analyzer-list probe and the audit build. Each row holds a fake dotnet open for writing (<see cref="BusyExecutable"/>),
/// calls the site without awaiting it, so its first start attempt fails with a real ETXTBSY, and then releases the file; the
/// retry reads the fake's answer. Unix only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class CatalogStartSitesTextFileBusyTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-catalog-busy-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task TheProbesVersionRead_RetriesABusyStartAsync()
    {
        await using FileStream writer = BusyExecutable.Create(_directory, "dotnet", "echo 10.0.100", out string dotnet);

        Task<string> run = AnalyzerListProbe.ReadSdkVersionAsync(dotnet, _directory, Token);
        await writer.DisposeAsync();

        Assert.Equal("10.0.100", await run);
    }

    [Fact]
    public async Task TheProbesMsbuildRead_RetriesABusyStartAsync()
    {
        const string Analyzer = "/packages/a/1.0.0/analyzers/dotnet/cs/A.dll";
        await using FileStream writer = BusyExecutable.Create(
            _directory, "dotnet", "echo '{\"Items\":{\"Analyzer\":[{\"FullPath\":\"" + Analyzer + "\"}]}}'", out string dotnet);

        Task<IReadOnlyList<string>> run = AnalyzerListProbe.RunMsbuildForAnalyzersAsync(dotnet, Path.Combine(_directory, "Probe.csproj"), Token);
        await writer.DisposeAsync();

        Assert.Equal([Analyzer], await run);
    }

    [Fact]
    public async Task TheAuditBuild_RetriesABusyStartAndReportsTheChildsExitAsync()
    {
        await using FileStream writer = BusyExecutable.Create(_directory, "dotnet", "echo built\nexit 3", out string dotnet);
        System.Diagnostics.ProcessStartInfo startInfo = AuditBuildRunner.BuildDotnetBuildStartInfo(
            dotnet, _directory, Path.Combine(_directory, "App.csproj"), Path.Combine(_directory, "audit.targets"), Path.Combine(_directory, "run"), usePolicy: false);

        Task<(int exit, string stdout, string stderr)> run = CatalogDotnetStart.RunAsync(startInfo, Token);
        await writer.DisposeAsync();

        (int exit, string stdout, _) = await run;
        Assert.Equal(3, exit);
        Assert.Contains("built", stdout, StringComparison.Ordinal);
    }
}
