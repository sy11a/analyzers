using System.Runtime.Versioning;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The build's NuGet http cache (N13 item 6): the build child names an empty directory inside the run's own temp
/// directory through NUGET_HTTP_CACHE_PATH, so the build needs no writable http-cache cover under $HOME; the restore keeps
/// its own cache. The fake dotnet records the variable it was started with. The fake is a shell script: Unix hosts only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildHttpCacheEnvironmentTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("sy11a-httpcache-").FullName;

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private string Recorded => Path.Combine(_scratch, "cache.log");

    private string RunDirectory => Path.Combine(_scratch, "run");

    private string FakeDotnet() =>
        FakeDotnets.Install(_scratch, "printf '%s\\n' \"$NUGET_HTTP_CACHE_PATH\" >> \"${0%/*}/cache.log\"\nexit 0");

    private async Task<string[]> RecordAsync(Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (AffectedException)
        {
            // The graph reader finds no *.ref.txt files after a fake dotnet; the recorded variable is what matters.
        }

        return File.Exists(Recorded) ? await File.ReadAllLinesAsync(Recorded, TestContext.Current.CancellationToken) : [];
    }

    [Fact]
    public async Task TheBuildChild_NamesAnEmptyHttpCacheDirectoryUnderTheRunTempRootAsync()
    {
        string dotnet = FakeDotnet();
        string expected = Path.Combine(RunDirectory, "nuget-http-cache");

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.csproj", RunDirectory, Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(expected, Assert.Single(recorded));
        Assert.True(Directory.Exists(expected));
        Assert.Empty(Directory.EnumerateFileSystemEntries(expected));
    }

    [Fact]
    public async Task TheRestoreChild_DoesNotUseTheBuildsPerRunHttpCacheAsync()
    {
        string dotnet = FakeDotnet();

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RestoreAsync("App.slnx", Path.Combine(_scratch, "t.targets"), RunDirectory, _scratch, dotnet, TestContext.Current.CancellationToken, sandbox: null));

        string cache = Assert.Single(recorded);
        Assert.False(cache.StartsWith(RunDirectory, StringComparison.Ordinal), cache);
        Assert.False(Directory.Exists(Path.Combine(RunDirectory, "nuget-http-cache")));
    }
}
