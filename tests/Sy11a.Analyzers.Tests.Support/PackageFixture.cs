using System.Diagnostics;
using Sy11a.Lint.Tests;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// Packs Sy11a.Analyzers once per run (or once per process outside a run) into a feed and hands out isolated consumer environments.
/// </summary>
public sealed class PackageFixture : IAsyncLifetime
{
    internal static TimeSpan CommandTimeout => TierTimeout.CommandBound;

    private string _root = string.Empty;

    public string RepositoryRoot { get; private set; } = string.Empty;

    public string FeedDirectory { get; private set; } = string.Empty;

    public string PackagePath { get; private set; } = string.Empty;

    public string PackageVersion { get; private set; } = string.Empty;

    /// <summary>
    /// The NuGet http cache of every consumer restore of this fixture. It is private to the fixture, not the machine's
    /// <c>~/.local/share/NuGet/http-cache</c>, which restores of other test runs write at the same moment (#399, a
    /// missing <c>nupkg_*.dat</c>). Each consumer has an empty packages folder, so the consumers of one fixture reuse
    /// what the first one downloaded: a cache per consumer would download every package again for each of them.
    /// </summary>
    internal string HttpCacheDirectory => Path.Combine(_root, "http-cache");

    public async ValueTask InitializeAsync()
    {
        RepositoryRoot = Sy11a.Lint.Tests.RepositoryRoot.Find();
        _root = Path.Combine(Path.GetTempPath(), "sy11a-tests-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(_root);

        // #1128: one pack per sy11a-test run, shared by every bucket that asks (the run directory is exported by the
        // test host); outside a run the feed is this fixture's own, packed once, as before.
        PackFeed feed = PackFeed.ForRepository(
            RepositoryRoot,
            async (feedDirectory, cancellationToken) =>
            {
                CommandResult result = await RunDotnetAsync(
                    RepositoryRoot,
                    ["pack", "src/Sy11a.Analyzers", "-o", feedDirectory],
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    cancellationToken);
                Assert.True(result.ExitCode is 0, "dotnet pack failed:" + Environment.NewLine + result.Describe());
            });
        PackedFeed packed = await feed.GetOrCreateAsync(PackFeed.RunDirectoryFromEnvironment(), Path.Combine(_root, "feed"), TestContext.Current.CancellationToken);
        FeedDirectory = packed.Directory;
        PackagePath = packed.PackagePath;
        PackageVersion = packed.Version;
    }

    public ValueTask DisposeAsync()
    {
        if (_root.Length > 0)
        {
            Directory.Delete(_root, recursive: true);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Copies the fixture into a fresh consumer root. <paramref name="architectureManifest"/> is written to the consumer
    /// root as <c>architecture.yaml</c> (by default <see cref="Lint.Tests.ArchitectureManifests.AllowEverything"/>, so the
    /// fixture builds as it did before the manifest was required); <see langword="null"/> writes none, for a fixture that
    /// carries its own manifest or tests a missing one.
    /// </summary>
    internal Consumer CreateConsumer(string fixtureName, string? architectureManifest = Lint.Tests.ArchitectureManifests.AllowEverything)
    {
        string root = Path.Combine(_root, "consumers", Guid.NewGuid().ToString("N"));
        string project = Path.Combine(root, fixtureName);
        string packages = Path.Combine(root, "packages");
        _ = Directory.CreateDirectory(packages);
        if (architectureManifest is null)
        {
            AssertNoArchitectureManifestAbove(root);
        }
        else
        {
            File.WriteAllText(Path.Combine(root, "architecture.yaml"), architectureManifest);
        }

        TestDirectories.Copy(Path.Combine(AppContext.BaseDirectory, "analyzer-fixtures", fixtureName), project);
        TestDirectories.Copy(Path.Combine(AppContext.BaseDirectory, "analyzer-fixtures", "BannedSymbolStubs"), Path.Combine(root, "BannedSymbolStubs"));

        File.WriteAllText(
            Path.Combine(root, "NuGet.config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="feed" value="{FeedDirectory}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>
            """);
        File.WriteAllText(
            Path.Combine(root, "Directory.Build.props"),
            $"""
            <Project>
              <PropertyGroup>
                <RestorePackagesPath>{packages}</RestorePackagesPath>
                <Sy11aAnalyzersVersion>{PackageVersion}</Sy11aAnalyzersVersion>
                <Xunit3Version>{ReadCentralVersion("xunit.v3")}</Xunit3Version>
                <Nullable>enable</Nullable>
                <UseSharedCompilation>false</UseSharedCompilation>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), "<Project />");
        File.Copy(Path.Combine(RepositoryRoot, "global.json"), Path.Combine(root, "global.json"));

        return new Consumer(root, project, packages, HttpCacheDirectory);
    }

    // The package takes the nearest architecture.yaml upward from the project directory. With no manifest at the consumer
    // root, a stray one above it (in the temp directory or higher) turns a missing manifest into a present one.
    private static void AssertNoArchitectureManifestAbove(string consumerRoot)
    {
        for (DirectoryInfo? directory = new DirectoryInfo(consumerRoot).Parent; directory is not null; directory = directory.Parent)
        {
            string stray = Path.Combine(directory.FullName, "architecture.yaml");
            Assert.False(File.Exists(stray), "an architecture.yaml above the consumer root would be found by the package's upward search: " + stray);
        }
    }

    private string ReadCentralVersion(string packageId)
    {
        return System.Xml.Linq.XDocument.Load(Path.Combine(RepositoryRoot, "Directory.Packages.props"))
            .Descendants("PackageVersion")
            .Single(e => string.Equals((string?)e.Attribute("Include"), packageId, StringComparison.OrdinalIgnoreCase))
            .Attribute("Version")!.Value;
    }

    internal static async Task<CommandResult> RunDotnetAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = DotnetStartInfo(workingDirectory, arguments, environment);
        string commandLine = "dotnet " + string.Join(' ', arguments);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(startInfo, commandLine, CommandTimeout, cancellationToken);
        return new CommandResult(exitCode, output, error, commandLine);
    }

    // The start of one dotnet command in <paramref name="workingDirectory"/>, in the gate's child environment with
    // <paramref name="environment"/> over it and the first-run experience off.
    internal static ProcessStartInfo DotnetStartInfo(string workingDirectory, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory, arguments);
        startInfo.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        ChildProcess.SetDotnetEnvironment(startInfo, environment);
        return startInfo;
    }
}
