using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The NuGet paths the sandbox must keep visible (decision 0009): the config chain as the real dotnet reports it, plus the
/// local feeds those files name. Real file system under /tmp and the real dotnet; Linux only.
/// </summary>
public sealed class NuGetConfigBindsTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-nugetbinds-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task OnlyExistingLocalFeeds_ComeBackAfterTheConfigFileAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The temp directory is /tmp, which only the Linux sandbox hides.");
        string dotnet = RealPackages.RealDotnet();
        string project = Directory.CreateDirectory(Path.Combine(_root, "repo", "src")).FullName;
        string relativeFeed = Directory.CreateDirectory(Path.Combine(_root, "repo", "feeds", "relative")).FullName;
        string absoluteFeed = Directory.CreateDirectory(Path.Combine(_root, "absolute-feed")).FullName;
        string fileUriFeed = Directory.CreateDirectory(Path.Combine(_root, "file-uri-feed")).FullName;
        string fallback = Directory.CreateDirectory(Path.Combine(_root, "fallback")).FullName;
        string config = Path.Combine(_root, "repo", "NuGet.config");
        await File.WriteAllTextAsync(
            config,
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="relative" value="feeds/relative" />
                <add key="absolute" value="{absoluteFeed}" />
                <add key="fileuri" value="file://{fileUriFeed}" />
                <add key="remote" value="https://api.nuget.org/v3/index.json" />
                <add key="env" value="%SY11A_NO_SUCH_VAR%/feed" />
                <add key="missing" value="{Path.Combine(_root, "no-such-feed")}" />
              </packageSources>
              <fallbackPackageFolders>
                <add key="fallback" value="{fallback}" />
              </fallbackPackageFolders>
            </configuration>
            """,
            TestContext.Current.CancellationToken);

        IReadOnlyList<string> binds = await NuGetConfigBinds.ResolveAsync(dotnet, project, TestContext.Current.CancellationToken);

        // The nearest config and its own paths come first; the machine-wide config chain (the user's home) follows.
        string[] expected = [config, relativeFeed, absoluteFeed, fileUriFeed, fallback];
        Assert.Equal(expected, binds.Take(expected.Length), StringComparer.Ordinal);
        Assert.DoesNotContain(binds, path => path.Contains("no-such-feed", StringComparison.Ordinal));
        Assert.DoesNotContain(binds, path => path.Contains("SY11A_NO_SUCH_VAR", StringComparison.Ordinal));
        Assert.DoesNotContain(binds, path => path.Contains("nuget.org", StringComparison.Ordinal));
        Assert.Equal(binds.Count, binds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task ConfigWithoutLocalSources_ContributesOnlyItselfAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The temp directory is /tmp, which only the Linux sandbox hides.");
        string dotnet = RealPackages.RealDotnet();
        string project = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string config = Path.Combine(project, "nuget.config");
        await File.WriteAllTextAsync(
            config,
            """
            <configuration>
              <packageSources>
                <clear />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>
            """,
            TestContext.Current.CancellationToken);

        IReadOnlyList<string> binds = await NuGetConfigBinds.ResolveAsync(dotnet, project, TestContext.Current.CancellationToken);

        Assert.Equal(config, binds[0]);
        Assert.DoesNotContain(binds, path => path.Contains("nuget.org", StringComparison.Ordinal));
    }
}
