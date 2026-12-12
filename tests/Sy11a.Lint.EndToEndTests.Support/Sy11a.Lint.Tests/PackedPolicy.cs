using System.Diagnostics;
using System.Reflection;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Packs Sy11a.Analyzers once per run (the run-scoped <see cref="PackFeed"/>, shared with the analyzer package's buckets) or once
/// per process outside a run, into a feed, and gives end-to-end repositories the package the way a consumer has it: restored
/// into a packages folder outside the repository (the one sy11a-lint is told to trust).
/// </summary>
public sealed class PackedPolicy : IAsyncLifetime
{
    private static readonly TimeSpan _packTimeout = TierTimeout.CommandBound;

    private string _root = string.Empty;

    /// <summary>
    /// The feed that holds the package: the run's read-only <c>pack-feed</c> folder inside a <c>sy11a-test</c> run, else this
    /// fixture's own. A test that needs to change the feed copies the package out first.
    /// </summary>
    public string FeedDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// The packages folder every consumer restores into; passed to sy11a-lint as NUGET_PACKAGES.
    /// </summary>
    public string PackagesDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// A private NuGet http cache of this fixture, so that its restores and the restores of sy11a-lint runs do not
    /// contend for the machine-wide cache with restores of parallel test assemblies; passed as NUGET_HTTP_CACHE_PATH.
    /// </summary>
    public string HttpCacheDirectory { get; private set; } = string.Empty;

    public string PackageVersion { get; private set; } = string.Empty;

    public IReadOnlyDictionary<string, string> Environment
    {
        get
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["NUGET_PACKAGES"] = PackagesDirectory,
                ["NUGET_HTTP_CACHE_PATH"] = HttpCacheDirectory,
            };
        }
    }

    public async ValueTask InitializeAsync()
    {
        _root = Path.Combine(E2eRoot.Path, "sy11a-lint-policy-" + Guid.NewGuid().ToString("N"));
        PackagesDirectory = Path.Combine(_root, "packages");
        HttpCacheDirectory = Path.Combine(_root, "http-cache");
        TestDirectories.Create(PackagesDirectory, HttpCacheDirectory);

        // #1128: one pack per sy11a-test run, shared with every other test process of the run that packs Sy11a.Analyzers
        // (the run directory is exported by the test host); outside a run the feed is this fixture's own, packed once.
        // The feed's lock serialises the pack with the other assemblies that pack the same project.
        string repositoryRoot = ToolHarness.FindRepositoryRoot();
        PackFeed feed = PackFeed.ForRepository(
            repositoryRoot,
            async (feedDirectory, cancellationToken) =>
            {
                (int exitCode, string output) = await TryRunDotnetAsync(
                    repositoryRoot, ["pack", "src/Sy11a.Analyzers", "-o", feedDirectory], "dotnet pack", environment: null, unset: [], cancellationToken);
                Assert.True(exitCode is 0, FailureMessage("dotnet pack", repositoryRoot, output));
            });
        PackedFeed packed = await feed.GetOrCreateAsync(PackFeed.RunDirectoryFromEnvironment(), Path.Combine(_root, "feed"), TestContext.Current.CancellationToken);
        FeedDirectory = packed.Directory;
        PackageVersion = packed.Version;

        await RestoreClosureAsync(TestContext.Current.CancellationToken);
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
    /// Makes the repository at <paramref name="root"/> consume the package: a NuGet.config with the feed and a
    /// Directory.Build.props that references it, the way a consumer does.
    /// </summary>
    public void Apply(string root)
    {
        WriteNuGetConfig(root);
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"), DirectoryBuildProps);
        File.WriteAllText(Path.Combine(root, "architecture.yaml"), ArchitectureManifests.AllowEverything);
    }

    /// <summary>
    /// The end-to-end repository of the fixture folder <paramref name="fixtureName"/> (next to the test assembly) at
    /// <paramref name="root"/>: the fixture files, the package applied, an empty Directory.Packages.props, a .gitignore for the
    /// build output and the repository's global.json.
    /// </summary>
    public void ApplyFixture(string fixtureName, string root)
    {
        ToolHarness.CopyDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", fixtureName), root);
        Apply(root);
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), "<Project />");
        File.WriteAllText(Path.Combine(root, ".gitignore"), "bin/\nobj/\n");
        File.Copy(Path.Combine(ToolHarness.FindRepositoryRoot(), "global.json"), Path.Combine(root, "global.json"));
    }

    /// <summary>
    /// Only the NuGet.config (feed, the machine's packages as a source, nuget.org) for a repository that references the package itself.
    /// The file goes into the directory above <paramref name="root"/>: NuGet reads it from there, while the repository
    /// itself keeps no nuget.config the lint would hold to the sources policy (the local feed is test infrastructure).
    /// </summary>
    public void WriteNuGetConfig(string root)
    {
        string machinePackages = System.Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        File.WriteAllText(
            Path.Combine(Path.GetDirectoryName(root)!, "NuGet.config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="feed" value="{FeedDirectory}" />
                <add key="machine" value="{machinePackages}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="feed"><package pattern="Sy11a.Analyzers" /></packageSource>
                <packageSource key="machine"><package pattern="*" /></packageSource>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);
    }

    public string DirectoryBuildProps
    {
        get
        {
            return $"""
                <Project>
                  <ItemGroup>
                    <PackageReference Include="Sy11a.Analyzers" Version="[{PackageVersion}]" PrivateAssets="all" />
                  </ItemGroup>
                </Project>
                """;
        }
    }

    /// <summary>
    /// Profile mode resolves the five closure packages in the packages folder before it builds, so the folder must hold
    /// them all, not only what a consumer restore happens to bring: a PackageDownload restore of the embedded closure.
    /// The trusted pairs are installed too: the gate's post-restore check hashes every trusted package whose folder exists,
    /// so a test's own restore must never be the first extraction of a closure package in this shared folder, or a
    /// parallel check would hash a half-written folder (#600).
    /// </summary>
    private async Task RestoreClosureAsync(CancellationToken cancellationToken)
    {
        // Only the lint's own tests know the closure (the file is linked into another test project that does not
        // reference Sy11a.Lint); the implementation of this hook lives in PackedPolicy.Closure.cs.
        List<(string Kind, string Id, string Version)> packages = [];
        ReadClosurePackages(packages);
        if (packages.Count is 0)
        {
            return;
        }

        string project = Path.Combine(_root, "closure");
        _ = Directory.CreateDirectory(project);
        WriteNuGetConfig(project);
        // NuGet allows one PackageDownload item per id, so the versions of an id share one item: Version="[a];[b]".
        string downloads = string.Join(
            System.Environment.NewLine,
            packages.GroupBy(p => p.Id, StringComparer.Ordinal).Select(
                g => $"    <PackageDownload Include=\"{g.Key}\" Version=\"{string.Join(';', g.Select(p => $"[{p.Version}]"))}\" />"));
        string projectFile = Path.Combine(project, "closure.csproj");
        await File.WriteAllTextAsync(
            projectFile,
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
            {downloads}
              </ItemGroup>
            </Project>
            """,
            cancellationToken);

        await RunDotnetAsync(project, ["restore", projectFile], "dotnet restore of the policy closure", environment: null, cancellationToken);

        foreach ((_, string id, string version) in packages)
        {
            string directory = Path.Combine(PackagesDirectory, id.ToLowerInvariant(), version.ToLowerInvariant());

            // NuGet writes .nupkg.metadata last, when the extraction is complete.
            Assert.True(
                Directory.Exists(directory) && File.Exists(Path.Combine(directory, ".nupkg.metadata")),
                $"the closure package {id} {version} is missing or half-extracted in {directory}");
        }
    }

    // The closure is embedded in Sy11a.Lint.dll. This file is also linked into a test project that does not reference
    // Sy11a.Lint; there the assembly does not load and nothing is restored. Gives the closure's entries with their kind
    // ("package" - the five packages the policy resolves - or "trusted" - the (id, version) pairs the gate trusts by
    // location), so a consumer of the list can take only the entries it needs.
    // Internal so the packed-lint-tool fixture (#1072) installs the same closure into the fixture home's packages root.
    internal static void ReadClosurePackages(List<(string Kind, string Id, string Version)> packages)
    {
        Assembly lint;
        try
        {
            lint = Assembly.Load("Sy11a.Lint");
        }
        catch (FileNotFoundException)
        {
            return;
        }

        using Stream stream = lint.GetManifestResourceStream("Sy11a.Lint.policy-closure.txt")
            ?? throw Xunit.Sdk.FailException.ForFailure("Sy11a.Lint.dll has no embedded resource Sy11a.Lint.policy-closure.txt.");
        using StreamReader reader = new(stream);
        int packageLines = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string[] parts = line.Split(' ');
            if (parts is ["package" or "trusted", string id, string version])
            {
                packageLines += parts[0] is "package" ? 1 : 0;
                packages.Add((parts[0], id, version));
            }
        }

        Assert.Equal(5, packageLines);
    }

    /// <summary>
    /// Runs one <c>dotnet</c> command (see <see cref="TryRunDotnetAsync"/>) and fails the test with the command's output when
    /// it exits non-zero.
    /// </summary>
    public async Task RunDotnetAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        string what,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken)
    {
        (int exitCode, string output) = await TryRunDotnetAsync(workingDirectory, arguments, what, environment, unset: [], cancellationToken);
        Assert.True(exitCode is 0, FailureMessage(what, workingDirectory, output));
    }

    /// <summary>
    /// The failure message of a <c>dotnet</c> command. A test report shows only the first line of a failure message, so that
    /// line names up to three of the distinct diagnostics in <paramref name="output"/> (its errors, else its warnings), with
    /// <paramref name="workingDirectory"/> stripped from their paths; the whole output follows on the next lines.
    /// </summary>
    public static string FailureMessage(string what, string workingDirectory, string output)
    {
        string prefix = Path.TrimEndingDirectorySeparator(workingDirectory) + Path.DirectorySeparatorChar;
        string[] lines =
        [
            .. output.Split('\n')
                .Select(line => line.Trim().Replace(prefix, string.Empty, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal),
        ];
        string[] errors = [.. lines.Where(line => line.Contains(": error ", StringComparison.Ordinal))];
        string[] diagnostics = errors.Length is 0 ? [.. lines.Where(line => line.Contains(": warning ", StringComparison.Ordinal))] : errors;
        string summary = diagnostics.Length is 0 ? string.Empty : " " + string.Join(" | ", diagnostics.Take(3));
        return what + " failed:" + summary + System.Environment.NewLine + output;
    }

    /// <summary>
    /// Runs one <c>dotnet</c> command with this fixture's NuGet caches (its packages folder for a restore), bounded by the
    /// tier's command timeout, and returns its exit code and its output (stdout and stderr). The entries of
    /// <paramref name="environment"/> are set last, so they win; the variables named in <paramref name="unset"/> are then
    /// removed from the child's environment.
    /// </summary>
    public async Task<(int ExitCode, string Output)> TryRunDotnetAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        string what,
        IReadOnlyDictionary<string, string>? environment,
        IReadOnlyCollection<string> unset,
        CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = StartInfo(workingDirectory, arguments, environment, unset);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(startInfo, what, _packTimeout, cancellationToken);
        return (exitCode, output + error);
    }

    // The child's start info: this fixture's NuGet caches, no inherited MSBuild state, then `environment` and `unset`.
    private ProcessStartInfo StartInfo(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        IReadOnlyCollection<string> unset)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory, arguments);
        startInfo.Environment["NUGET_HTTP_CACHE_PATH"] = HttpCacheDirectory;
        if (arguments[0] is "restore")
        {
            startInfo.Environment["NUGET_PACKAGES"] = PackagesDirectory;
        }

        ChildProcess.SetDotnetEnvironment(startInfo, environment);
        foreach (string name in unset)
        {
            _ = startInfo.Environment.Remove(name);
        }

        return startInfo;
    }
}
