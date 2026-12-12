using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The packed sy11a-lint in the DEFAULT layout a consumer's home holds (#1072): the tool is packed once from
/// <c>src/Sy11a.Lint</c> into a temp feed (with the Sy11a.Analyzers policy package it pairs with) and INSTALLED into a
/// fixture home's default packages root - <c>&lt;home&gt;/.nuget/packages</c>, the spelling <c>dotnet</c> resolves when
/// NUGET_PACKAGES is unset - the way a local (manifest) tool or a restore of the packed package lands there. The run
/// that uses this fixture executes the INSTALLED <c>Sy11a.Lint.dll</c>, never a build output, so the tool's own
/// directory (a read-only path of the restore plan) lies INSIDE the run's packages root - exactly the #1072 shape. The
/// fixture home also holds the user NuGet.Config NuGet writes on first use, so <c>~/.nuget</c> is warm the way a
/// machine that has installed packages is: the restore sandbox binds the real packages root read-only, and the check's
/// restore resolves every package (the tool's own, the policy closure) from it without writing.
/// </summary>
public sealed class PackedLintTool : IAsyncLifetime, IPackAttempts
{
    private string _root = string.Empty;

    // The directories one reset between two pack attempts removes and recreates, fixed once the paths are known.
    private string[] _resetRemove = [];

    private string[] _resetRecreate = [];

    public string FeedDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// The fixture home: the HOME the run under this fixture uses.
    /// </summary>
    public string HomeDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// The DEFAULT-layout packages root: <c>&lt;home&gt;/.nuget/packages</c>, holding the installed tool and the policy
    /// closure, so the sandboxed restore (the real tree bound read-only) writes nothing there.
    /// </summary>
    public string PackagesRoot { get; private set; } = string.Empty;

    /// <summary>
    /// The installed tool's own directory - what sy11a-lint sees as its <c>AppContext.BaseDirectory</c> at run time;
    /// under <see cref="PackagesRoot"/> by construction, which the row asserts.
    /// </summary>
    public string ToolDirectory { get; private set; } = string.Empty;

    public string PackageVersion { get; private set; } = string.Empty;

    /// <summary>
    /// The version of the sy11a.analyzers package the tool's embedded closure names - the POLICY package's version,
    /// which a consumer must pin; it equals <see cref="PackageVersion"/> only because release-please bumps both.
    /// </summary>
    public string PolicyPackageVersion { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        _root = Path.Combine(E2eRoot.Path, "sy11a-lint-packed-home-" + Guid.NewGuid().ToString("N"));
        FeedDirectory = Path.Combine(_root, "feed");
        HomeDirectory = Path.Combine(_root, "home");
        PackagesRoot = Path.Combine(HomeDirectory, ".nuget", "packages");
        _ = Directory.CreateDirectory(FeedDirectory);
        _ = Directory.CreateDirectory(PackagesRoot);
        _resetRemove = [FeedDirectory, PackagesRoot, Path.Combine(_root, "install"), Path.Combine(HomeDirectory, ".nuget", "NuGet")];
        _resetRecreate = [FeedDirectory, PackagesRoot];
        try
        {
            await ConsistentPack.RunAsync(PackAttempts, this, cancellationToken);
        }
        catch (Exception)
        {
            Remove(_root);
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_root.Length > 0)
        {
            Remove(_root);
        }

        return ValueTask.CompletedTask;
    }

    // The flake of #1051 (SY-TRUST "hash differs" on a clean packed-tool run): the tool's embedded closure is hashed by
    // the Lint Release build, the policy package is packed later from the siblings' bin/Release - two steps, with the
    // siblings' Release outputs shared by every other build of the working tree. PackLock serialises only the pack
    // fixtures; any other build in the tree that rebuilds those Release siblings (every Debug build of Sy11a.Lint
    // does, see the closure target in Sy11a.Lint.csproj) between the two steps leaves a tool and a package from two
    // different compilations. The retry (ConsistentPack) rebuilds and repacks until the installed package matches the
    // installed tool's own closure - what the tool itself checks at run time - and a still-inconsistent result fails
    // there with the differing files, not later as an SY-TRUST of the run under test.
    private const int PackAttempts = 4;

    async Task IPackAttempts.PackAndInstallAsync(CancellationToken cancellationToken)
    {
        await PackAsync(cancellationToken);

        // The user NuGet.Config, as NuGet itself writes it on first use: the file that makes ~/.nuget warm (the warmth
        // test wants the config AND the packages root; the packages root already holds the tool).
        string config = Path.Combine(HomeDirectory, ".nuget", "NuGet", "NuGet.Config");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        await File.WriteAllTextAsync(
            config,
            """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>
            """,
            cancellationToken);

        await RestoreIntoThePackagesRootAsync(cancellationToken);
        AssertTheInstalledLayout();
    }

    List<string> IPackAttempts.FindMismatches()
    {
        return PolicyClosureComparison.FindMismatches(
            Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(ToolDirectory, "Sy11a.Lint.dll"))),
            Path.Combine(PackagesRoot, "sy11a.analyzers", PolicyPackageVersion.ToLowerInvariant()));
    }

    void IPackAttempts.Reset() => PackDirectories.Reset(_resetRemove, _resetRecreate);

    // The pack spelling the release flow itself uses (decision 0007: build first, then the packs): a BARE
    // `dotnet pack` of Sy11a.Lint re-runs the pack's TFM-content walk, which builds the transitive self-policy
    // analyzer projects (netstandard2.0) under this net11.0 project's globals and fails with NETSDK1005 on the
    // current SDK; with the Release build done first, --no-build packs the built outputs and the walk never runs.
    // The Release build computes the policy closure's hashes (the Release siblings), so both packages carry the
    // same tree's bytes, and the pack lock serialises those shared Release trees with the other pack fixtures.
    private async Task PackAsync(CancellationToken cancellationToken)
    {
        string repository = ToolHarness.FindRepositoryRoot();
        using PackLock packLock = await PackLock.AcquireAsync(cancellationToken);
        await DotnetAsync(
            repository,
            ["build", "src/Sy11a.Lint", "-c", "Release"],
            "dotnet build of Sy11a.Lint (Release)",
            cancellationToken);
        await DotnetAsync(
            repository,
            ["pack", "src/Sy11a.Lint", "-c", "Release", "--no-build", "-o", FeedDirectory],
            "dotnet pack of Sy11a.Lint",
            cancellationToken);
        await DotnetAsync(
            repository,
            ["pack", "src/Sy11a.Analyzers", "-c", "Release", "--no-build", "-o", FeedDirectory],
            "dotnet pack of Sy11a.Analyzers",
            cancellationToken);
        string package = Assert.Single(Directory.GetFiles(FeedDirectory, "Sy11a.Lint.*.nupkg"));
        PackageVersion = Path.GetFileNameWithoutExtension(package)["Sy11a.Lint.".Length..];
    }

    // The install: one PackageDownload restore that extracts the packed tool and the policy closure (the five packages
    // the embedded closure names, sy11a.analyzers included) INTO the default packages root, with --packages over any
    // inherited NUGET_PACKAGES. The source mapping makes the feed the ONLY source of the two Sy11a packages: the
    // machine's global packages folder holds the RELEASED sy11a.lint 0.34.0, and a fallback source would let that
    // stale tool - without the fix this repository pins - shadow the freshly packed one. `dotnet tool install
    // --tool-path` would put the bits in the tool path's own .store instead - not the default layout this fixture pins.
    private async Task RestoreIntoThePackagesRootAsync(CancellationToken cancellationToken)
    {
        string install = Path.Combine(_root, "install");
        _ = Directory.CreateDirectory(install);
        List<(string Kind, string Id, string Version)> closure = [];
        PackedPolicy.ReadClosurePackages(closure);
        List<(string Kind, string Id, string Version)> packages = [.. closure.Where(p => p.Kind is "package")];
        PolicyPackageVersion = packages.Single(p => p.Id.Equals("Sy11a.Analyzers", StringComparison.OrdinalIgnoreCase)).Version;
        string downloads = string.Join(
            Environment.NewLine,
            packages.GroupBy(p => p.Id, StringComparer.Ordinal).Select(
                g => $"    <PackageDownload Include=\"{g.Key}\" Version=\"{string.Join(';', g.Select(p => $"[{p.Version}]"))}\" />"));
        string machinePatterns = MachinePatterns();
        await File.WriteAllTextAsync(
            Path.Combine(install, "NuGet.config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="feed" value="{FeedDirectory}" />
                <add key="machine" value="{MachinePackages()}" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="feed">
                  <package pattern="Sy11a.Lint" />
                  <package pattern="Sy11a.Analyzers" />
                </packageSource>
                <packageSource key="machine">
                {machinePatterns}
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """,
            cancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(install, "install.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageDownload Include="Sy11a.Lint" Version="[{PackageVersion}]" />
            {downloads}
              </ItemGroup>
            </Project>
            """,
            cancellationToken);
        await DotnetAsync(
            install,
            ["restore", "install.csproj", "--packages", PackagesRoot],
            "the install of the packed tool into the default packages root",
            cancellationToken);
    }

    /// <summary>
    /// Makes a repo consume the policy package from THIS fixture's feed at the POLICY version (the closure's, not the
    /// lint's): the one source of truth for the feed path, the version and the machine-packages path. Writes a
    /// NuGet.config in <paramref name="wrapperDirectory"/> (above the repo) mapping Sy11a.Analyzers to the feed only and
    /// the four third-party policy ids to the machine source, and a Directory.Build.props in
    /// <paramref name="repositoryRoot"/> pinning <c>Sy11a.Analyzers</c>. The packed Release bytes are the ones the
    /// tool's closure names; PackedPolicy's DEBUG pack is another configuration's bytes, and the old row's only
    /// candidate for Sy11a.Analyzers was that pack (the machine cache never won through the mapping - the exact-id
    /// pattern beat its <c>*</c> - so this removes a latent wrong-source trap, not an observed failure).
    /// </summary>
    public async Task WriteFeedConsumptionAsync(string wrapperDirectory, string repositoryRoot, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(
            Path.Combine(wrapperDirectory, "NuGet.config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="feed" value="{FeedDirectory}" />
                <add key="machine" value="{MachinePackages()}" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="feed">
                  <package pattern="Sy11a.Analyzers" />
                </packageSource>
                <packageSource key="machine">
                {MachinePatterns()}
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """,
            cancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(repositoryRoot, "Directory.Build.props"),
            $"""
            <Project>
              <ItemGroup>
                <PackageReference Include="Sy11a.Analyzers" Version="[{PolicyPackageVersion}]" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """,
            cancellationToken);
    }

    /// <summary>
    /// Where the policy bytes are, for a failure message built AFTER the run: the pinned version, the feed, the
    /// sy11a.analyzers folder in the run's packages root and the SHA-256 of EVERY file under it (dlls, build/ and
    /// buildTransitive/ files alike). An unreadable file never fails the caller - the error text stands in for the hash.
    /// </summary>
    public async Task<string> DescribePolicyPackageAsync(CancellationToken cancellationToken)
    {
        string folder = Path.Combine(PackagesRoot, "sy11a.analyzers", PolicyPackageVersion.ToLowerInvariant());
        List<string> lines = [];
        if (Directory.Exists(folder))
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                string hash;
                try
                {
                    hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file, cancellationToken)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    hash = "(unreadable: " + ex.Message + ")";
                }

                lines.Add("    " + Path.GetRelativePath(folder, file) + " sha256=" + hash);
            }
        }
        else
        {
            lines.Add("    (folder missing)");
        }

        return "policy provenance: sy11a.analyzers " + PolicyPackageVersion + " pinned from feed " + FeedDirectory
            + "; package folder after the run " + folder + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    // The four third-party policy packages (the closure's package lines but sy11a.analyzers) as explicit machine-source patterns.
    private static string MachinePatterns()
    {
        List<(string Kind, string Id, string Version)> closure = [];
        PackedPolicy.ReadClosurePackages(closure);
        return string.Join(
            Environment.NewLine,
            closure.Where(p => p.Kind is "package" && p.Id is not "Sy11a.Analyzers").Select(p => $"    <package pattern=\"{p.Id}\" />"));
    }

    private void AssertTheInstalledLayout()
    {
        ToolDirectory = Path.Combine(PackagesRoot, "sy11a.lint", PackageVersion.ToLowerInvariant(), "tools", "net11.0", "any");
        Assert.True(
            File.Exists(Path.Combine(ToolDirectory, "Sy11a.Lint.dll")),
            "the packed tool did not land at the default layout's path: " + ToolDirectory);
        List<(string Kind, string Id, string Version)> closure = [];
        PackedPolicy.ReadClosurePackages(closure);
        foreach ((string _, string id, string version) in closure.Where(p => p.Kind is "package"))
        {
            string directory = Path.Combine(PackagesRoot, id.ToLowerInvariant(), version.ToLowerInvariant());
            Assert.True(
                Directory.Exists(directory) && File.Exists(Path.Combine(directory, ".nupkg.metadata")),
                $"the closure package {id} {version} is missing or half-extracted in {directory}");
        }

        // The installed tool is THIS tree's Release build: another Sy11a.Lint 0.34.0 on a source (the machine cache
        // holds the released one) would install without the fix the row pins and pass the install checks silently.
        byte[] installed = SHA256.HashData(File.ReadAllBytes(Path.Combine(ToolDirectory, "Sy11a.Lint.dll")));
        string built = Path.Combine(ToolHarness.FindRepositoryRoot(), "src", "Sy11a.Lint", "bin", "Release", "net11.0", "Sy11a.Lint.dll");
        Assert.True(
            installed.SequenceEqual(SHA256.HashData(File.ReadAllBytes(built))),
            "the installed sy11a-lint is not this tree's Release build; a stale Sy11a.Lint from another source shadowed the packed one");
    }

    // The machine's global packages folder as a folder source: the four third-party policy packages the lint's own
    // build PackageDownloads are there, so the install resolves offline; the tool and the policy package come from the feed.
    private static string MachinePackages()
    {
        return Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    }

    private static async Task DotnetAsync(string workingDirectory, IReadOnlyList<string> arguments, string what, CancellationToken cancellationToken)
    {
        ProcessStartInfo startInfo = ChildProcess.DotnetStartInfo(workingDirectory, arguments);
        ChildProcess.SetDotnetEnvironment(startInfo, environment: null);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            startInfo,
            what,
            TierTimeout.CommandBound,
            cancellationToken);
        Assert.True(
            exitCode is 0,
            string.Create(CultureInfo.InvariantCulture, $"{what} failed (exit {exitCode}):") + Environment.NewLine + output + error);
    }

    // A cleanup error never hides the failure that led here.
    private static void Remove(string root) => PackDirectories.Remove(root);
}
