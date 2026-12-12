using System.Diagnostics;

namespace Sy11a.Lint.Tests;

// The child environment's NuGet http cache (issue #399): private to this test process unless the caller names one.
public sealed class ChildProcessEnvironmentTests
{
    [Fact]
    public void SetDotnetEnvironment_WithoutACallerCache_UsesThisProcesssPrivateHttpCache()
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory: null, []);

        ChildProcess.SetDotnetEnvironment(startInfo, environment: null);

        string? cache = startInfo.Environment["NUGET_HTTP_CACHE_PATH"];
        Assert.Equal(ChildProcess.HttpCacheDirectory, cache);
        Assert.True(Directory.Exists(cache));
        Assert.False(cache.StartsWith(Path.GetTempPath(), StringComparison.Ordinal), cache);
    }

    [Fact]
    public void SetDotnetEnvironment_WithACallerCache_TheCallersCacheWins()
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory: null, []);

        ChildProcess.SetDotnetEnvironment(
            startInfo,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["NUGET_HTTP_CACHE_PATH"] = "/fixture/http-cache" });

        Assert.Equal("/fixture/http-cache", startInfo.Environment["NUGET_HTTP_CACHE_PATH"]);
    }

    [Fact]
    public void SetDotnetEnvironment_LeavesTheGlobalPackagesFolderAlone()
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory: null, []);
        string? inherited = startInfo.Environment.TryGetValue("NUGET_PACKAGES", out string? value) ? value : null;

        ChildProcess.SetDotnetEnvironment(startInfo, environment: null);

        Assert.Equal(inherited, startInfo.Environment.TryGetValue("NUGET_PACKAGES", out string? after) ? after : null);
    }

    [Fact]
    public void HttpCacheDirectory_IsOneFolderForTheWholeProcess()
        => Assert.Same(ChildProcess.HttpCacheDirectory, ChildProcess.HttpCacheDirectory);
}
