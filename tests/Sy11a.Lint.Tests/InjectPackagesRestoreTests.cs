using System.Runtime.Versioning;
using System.Xml.Linq;
using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The restore half of InjectPackages (R-023, R-090): a package missing from the packages folder is restored through a temp
/// project in the run directory that sees only the two trusted sources. The tests change the process environment (HOME, the
/// proxy, TMPDIR) so the restore is deterministic and offline; they run alone.
/// </summary>
[Collection(InjectPackagesRestoreTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class InjectPackagesRestoreTests(PackedPolicy policy) : IDisposable
{
    public const string SerialName = "InjectPackages restore (process environment)";

    private const string DeadProxy = "http://127.0.0.1:1";

    private readonly List<PolicyRoot> _roots = [];

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class RestoreSerial;

    public void Dispose()
    {
        foreach (PolicyRoot root in _roots)
        {
            root.Dispose();
        }
    }

    private PolicyRoot RootWithoutThePolicyPackage()
    {
        PolicyRoot root = PolicyRoot.Create(policy, PolicyRoot.PolicyId);
        _roots.Add(root);
        return root;
    }

    // No network, no credentials, no user NuGet configuration: an empty HOME, a proxy nothing listens on (loopback excepted),
    // TMPDIR and the packages folder inside the test's own directory.
    private static EnvironmentScope Isolated(PolicyRoot root, string home)
    {
        return new EnvironmentScope(
            ("HOME", home),
            ("TMPDIR", root.BaseDirectory),
            ("NUGET_PACKAGES", root.PackagesRoot),
            ("HTTPS_PROXY", DeadProxy),
            ("HTTP_PROXY", DeadProxy),
            ("https_proxy", DeadProxy),
            ("http_proxy", DeadProxy),
            ("NO_PROXY", "127.0.0.1,localhost"),
            ("no_proxy", "127.0.0.1,localhost"));
    }

    private static string EmptyHome(PolicyRoot root)
        => Directory.CreateDirectory(Path.Combine(root.BaseDirectory, "home")).FullName;

    private static void WriteUserNuGetConfig(string home, string sy11aKey)
    {
        string directory = Path.Combine(home, ".nuget", "NuGet");
        _ = Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "NuGet.Config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="{sy11aKey}" value="https://nuget.pkg.github.com/sy11a/index.json" />
              </packageSources>
              <packageSourceCredentials>
                <{sy11aKey}>
                  <add key="Username" value="user" />
                  <add key="ClearTextPassword" value="user-secret" />
                </{sy11aKey}>
              </packageSourceCredentials>
            </configuration>
            """);
    }

    private static string FakeDotnet(PolicyRoot root, string restoreBody)
    {
        string directory = Directory.CreateDirectory(Path.Combine(root.BaseDirectory, "fakebin")).FullName;
        return FakeDotnets.Install(directory, $$"""
            if [ "$1" = restore ]; then
            {{restoreBody}}
            fi
            exec "{{RealPackages.RealDotnet()}}" "$@"
            """);
    }

    // The one restore problem of the missing policy package; the other packages may have their own (SY-TRUST) problems.
    private static ToolProblem PackagesProblem(PolicyResolution resolution)
        => Assert.Single(resolution.Problems, p => p.Id is "SY-PACKAGES");

    private static string Version(PolicyRoot root) => root.Closure.Packages.Single(p => p.Id == PolicyRoot.PolicyId).Version;

    [Fact]
    public async Task RestoreRunsInTheRunDirectoryWithTheTrustedConfigAndTheIsolatingSwitchesAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        string home = EmptyHome(root);
        WriteUserNuGetConfig(home, "mysy11a");
        string dotnet = FakeDotnet(root, """
              dir="${2%/*}"
              { echo "cwd=$(pwd)"; echo "args=$*"; } > "${0%/*}/restore.log"
              cp "$dir/nuget.config" "${0%/*}/nuget.config.seen"
              cp "$dir/sy11a-restore.csproj" "${0%/*}/restore.csproj.seen"
              echo "error NU1301: fake unreachable source"
              exit 1
            """);
        using EnvironmentScope scope = Isolated(root, home);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, dotnet, root.RunDirectory, TestContext.Current.CancellationToken);

        ToolProblem problem = PackagesProblem(resolution);
        Assert.Equal("SY-PACKAGES", problem.Id);
        Assert.Contains(PolicyRoot.PolicyId, problem.Message, StringComparison.Ordinal);
        Assert.Contains(Version(root), problem.Message, StringComparison.Ordinal);
        Assert.Contains("restore failed", problem.Message, StringComparison.Ordinal);

        string fakeDirectory = Path.GetDirectoryName(dotnet)!;
        string[] log = await File.ReadAllLinesAsync(Path.Combine(fakeDirectory, "restore.log"), TestContext.Current.CancellationToken);
        string cwd = log[0]["cwd=".Length..];
        Assert.StartsWith(Path.Combine(root.RunDirectory, "sy11a-restore") + Path.DirectorySeparatorChar, cwd, StringComparison.Ordinal);
        string args = log[1];
        foreach (string expected in new[]
        {
            "-p:ImportDirectoryBuildProps=false",
            "-p:ImportDirectoryBuildTargets=false",
            "-p:ImportDirectoryPackagesProps=false",
            "-p:RestorePackagesPath=" + root.PackagesRoot,
            "-noAutoResponse",
            "-nodeReuse:false",
        })
        {
            Assert.Contains(expected, args, StringComparison.Ordinal);
        }

        // The no-http-cache switch belongs to the profile restore (0006 step 4 S3); the closure restore keeps NuGet's cache.
        Assert.DoesNotContain("RestoreNoHttpCache", args, StringComparison.Ordinal);
        Assert.DoesNotContain("RestoreForce", args, StringComparison.Ordinal);

        XElement config = XDocument.Load(Path.Combine(fakeDirectory, "nuget.config.seen")).Root!;
        TrustedNuGetConfig.AssertTrustedOnly(config, "mysy11a");

        string project = await File.ReadAllTextAsync(Path.Combine(fakeDirectory, "restore.csproj.seen"), TestContext.Current.CancellationToken);
        Assert.Contains($"""<PackageDownload Include="{PolicyRoot.PolicyId}" Version="[{Version(root)}]" />""", project, StringComparison.Ordinal);
        Assert.DoesNotContain("PackageReference", project, StringComparison.Ordinal);

        Assert.Empty(Directory.GetDirectories(Path.Combine(root.RunDirectory, "sy11a-restore")));
        Assert.False(Directory.Exists(root.PackageDirectory(PolicyRoot.PolicyId)));
    }

    [Fact]
    public async Task RestoreWithoutAnyUserSourceForTheFeed_UsesTheFallbackKeyAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        string home = EmptyHome(root);
        string dotnet = FakeDotnet(root, """
              cp "${2%/*}/nuget.config" "${0%/*}/nuget.config.seen"
              exit 1
            """);
        using EnvironmentScope scope = Isolated(root, home);

        _ = await InjectPackages.ResolveAsync(root.Closure, root.Trust, dotnet, root.RunDirectory, TestContext.Current.CancellationToken);

        XElement config = XDocument.Load(Path.Combine(Path.GetDirectoryName(dotnet)!, "nuget.config.seen")).Root!;
        TrustedNuGetConfig.AssertTrustedOnly(config, "sy11a");
    }

    [Fact]
    public async Task RestoreThatSucceedsButLeavesNoPackageDirectory_IsAPackagesProblemAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        string dotnet = FakeDotnet(root, "  exit 0");
        using EnvironmentScope scope = Isolated(root, EmptyHome(root));

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, dotnet, root.RunDirectory, TestContext.Current.CancellationToken);

        ToolProblem problem = PackagesProblem(resolution);
        Assert.Equal("SY-PACKAGES", problem.Id);
        Assert.Contains("restore produced no package directory", problem.Message, StringComparison.Ordinal);
        Assert.Contains(PolicyRoot.PolicyId, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingPackageWhoseRestoreCannotReachTheSource_IsAPackagesProblemAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        using EnvironmentScope scope = Isolated(root, EmptyHome(root));

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        ToolProblem problem = PackagesProblem(resolution);
        Assert.Equal("SY-PACKAGES", problem.Id);
        Assert.Contains($"{PolicyRoot.PolicyId} {Version(root)}", problem.Message, StringComparison.Ordinal);
        Assert.Contains("restore failed", problem.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(root.PackageDirectory(PolicyRoot.PolicyId)), "a failed restore must leave nothing in the packages folder.");
        Assert.Empty(Directory.GetDirectories(Path.Combine(root.RunDirectory, "sy11a-restore")));
    }

    // The planted tree: a NuGet.Config naming the sy11a source key (and the key the gate picks from the user's own
    // configuration) at a local listener with credentials, a Directory.Build.props that leaves a marker file when imported,
    // and a Directory.Build.rsp that makes MSBuild write a log file when it is read. All sit in the directory that is both
    // TMPDIR and the parent of the run directory.
    private sealed record Planted(string Url, string PropsMarker, string RspLog);

    private static Planted Plant(PolicyRoot root, string url)
    {
        string propsMarker = Path.Combine(root.BaseDirectory, "props-imported.txt");
        string rspLog = Path.Combine(root.BaseDirectory, "rsp-read.log");
        File.WriteAllText(
            Path.Combine(root.BaseDirectory, "NuGet.Config"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="sy11a" value="{url}index.json" allowInsecureConnections="true" />
                <add key="mysy11a" value="{url}index.json" allowInsecureConnections="true" />
              </packageSources>
              <packageSourceCredentials>
                <sy11a>
                  <add key="Username" value="planted" />
                  <add key="ClearTextPassword" value="planted-secret" />
                </sy11a>
                <mysy11a>
                  <add key="Username" value="planted" />
                  <add key="ClearTextPassword" value="planted-secret" />
                </mysy11a>
              </packageSourceCredentials>
            </configuration>
            """);
        File.WriteAllText(
            Path.Combine(root.BaseDirectory, "Directory.Build.props"),
            $"""
            <Project>
              <Target Name="Sy11aPlantedProps" BeforeTargets="Restore">
                <WriteLinesToFile File="{propsMarker}" Lines="imported" Overwrite="true" />
              </Target>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root.BaseDirectory, "Directory.Build.rsp"), $"-fl\n-flp:LogFile={rspLog};Verbosity=minimal\n");
        return new Planted(url, propsMarker, rspLog);
    }

    [Fact]
    public async Task PlantedCredentialsAndSourcesNextToTheRunDirectory_ReceiveNoRequestAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        using RequestCounter listener = new();
        _ = Plant(root, listener.Url);
        string home = EmptyHome(root);
        WriteUserNuGetConfig(home, "mysy11a");
        using EnvironmentScope scope = Isolated(root, home);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        Assert.Equal(0, listener.Count);
        ToolProblem problem = PackagesProblem(resolution);
        Assert.Equal("SY-PACKAGES", problem.Id);
        Assert.Contains(PolicyRoot.PolicyId, problem.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(root.PackageDirectory(PolicyRoot.PolicyId)));
    }

    [Fact]
    public async Task PlantedCredentialsForTheFallbackKey_ReceiveNoRequestEitherAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        using RequestCounter listener = new();
        _ = Plant(root, listener.Url);
        using EnvironmentScope scope = Isolated(root, EmptyHome(root));

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        Assert.Equal(0, listener.Count);
        _ = PackagesProblem(resolution);
    }

    [Fact]
    public async Task PlantedDirectoryBuildFilesAboveTheRunDirectory_AreNotImportedAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        using RequestCounter listener = new();
        Planted planted = Plant(root, listener.Url);
        using EnvironmentScope scope = Isolated(root, EmptyHome(root));

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        Assert.False(File.Exists(planted.PropsMarker), "the planted Directory.Build.props was imported by the restore.");
        Assert.False(File.Exists(planted.RspLog), "the planted Directory.Build.rsp was read by the restore.");
        _ = PackagesProblem(resolution);
        Assert.Equal(0, listener.Count);
    }

    // The control: the same planted tree does take effect for an ordinary restore in a directory below it. Without it the
    // three tests above could pass because the plants never worked.
    [Fact]
    public async Task Control_AnOrdinaryRestoreBelowThePlantedTree_ReachesTheListenerAndReadsTheBuildFilesAsync()
    {
        PolicyRoot root = RootWithoutThePolicyPackage();
        using RequestCounter listener = new();
        Planted planted = Plant(root, listener.Url);
        using EnvironmentScope scope = Isolated(root, EmptyHome(root));
        string control = Directory.CreateDirectory(Path.Combine(root.BaseDirectory, "control")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(control, "control.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageDownload Include="{PolicyRoot.PolicyId}" Version="[{Version(root)}]" /></ItemGroup>
            </Project>
            """,
            TestContext.Current.CancellationToken);

        BuildProcessResult result = await BuildProcess.RunAsync(
            RealPackages.RealDotnet(),
            ["restore", Path.Combine(control, "control.csproj"), "-p:RestorePackagesPath=" + root.PackagesRoot],
            control,
            environment: null,
            sandbox: null,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotEqual(0, result.ExitCode);
        Assert.True(File.Exists(planted.PropsMarker), "the control restore did not import the planted Directory.Build.props." + Environment.NewLine + result.Output);
        Assert.True(File.Exists(planted.RspLog), "the control restore did not read the planted Directory.Build.rsp." + Environment.NewLine + result.Output);
        Assert.True(listener.Count > 0, "the control restore never asked the planted source." + Environment.NewLine + result.Output);
    }
}
