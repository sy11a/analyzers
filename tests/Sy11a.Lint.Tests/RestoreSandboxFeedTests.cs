using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A restore from the GitHub Packages feed works inside the restore sandbox (decision 0009): the network stays shared and
/// the user's NuGet credentials stay readable. No other test restores from the real feed, so this one does, with a package
/// that lives only there. It needs the network and the user's <c>github</c> credentials in <c>~/.nuget/NuGet/NuGet.Config</c>
/// (the setup <c>sy11a-nuget-pat</c> keeps), and is skipped without them.
/// </summary>
public sealed class RestoreSandboxFeedTests : IDisposable
{
    private const string Package = "Sy11a.Analyzers";
    private const string PackageVersion = "0.22.0";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-restore-feed-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task RestoreOfAPackageThatLivesOnlyOnTheGitHubFeed_WorksInsideTheRestoreSandboxAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox is Linux only");
        Assert.SkipUnless(HasGitHubCredentials(), "no github credentials in the user's NuGet.Config");
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        string runDir = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        await File.WriteAllTextAsync(Path.Combine(repository, "NuGet.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
                <add key="github" value="https://nuget.pkg.github.com/sy11a/index.json" protocolVersion="3" />
              </packageSources>
            </configuration>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(repository, "App.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="{Package}" Version="{PackageVersion}" />
              </ItemGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        string dotnet = RealPackages.RealDotnet();
        BuildRequest request = BuildRequestBuilder.Full(repository, dotnet, new TrustRoots(packages, Path.GetDirectoryName(dotnet)!, sdkVersion: null, repository));
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["RestorePackagesPath"] = packages };

        // The sandbox carries the bwrap resolved once with the repository as the root (#951, through #961's ownership
        // check); a host with no trusted, root-owned bwrap skips.
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host");

        // #1438 part b: the restore fetches through its own network namespace (setpriv, unshare and pasta), never the host's.
        RestoreNetworkPrograms network = await AnyRestoreNetwork.RequireUsableAsync(repository, resolution.Path, TestContext.Current.CancellationToken);

        BuildResult result = await BuildRunner.RestoreAsync(
            request.Target,
            request.TargetsPath,
            runDir,
            repository,
            dotnet,
            TestContext.Current.CancellationToken,
            properties,
            injectFile: null,
            BuildSandboxPlan.ForRestore(request, runDir, resolution.Path, network));

        Assert.True(result.ExitCode is 0, "the sandboxed restore failed." + Environment.NewLine + result.Output);
        Assert.True(
            Directory.Exists(Path.Combine(packages, Package.ToLowerInvariant(), PackageVersion)),
            "the package is not in the packages folder." + Environment.NewLine + result.Output);
    }

    private static bool HasGitHubCredentials()
    {
        string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "NuGet", "NuGet.Config");
        return File.Exists(config) && File.ReadAllText(config).Contains("<github>", StringComparison.Ordinal);
    }

}
