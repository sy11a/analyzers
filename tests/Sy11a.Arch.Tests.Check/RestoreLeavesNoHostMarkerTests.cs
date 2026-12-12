using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Tests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The restore of <c>sy11a-arch</c> runs in the build sandbox (#1369, map row 3): repository code that runs during the restore
/// (an <c>InitialTargets</c> Exec and a target hooked on the restore) can write the repository, never the real <c>$HOME</c>. The
/// row runs the tool as a child process (the commands write to the console and register MSBuild themselves) on a consumer whose
/// restore-time code writes a marker into a test-owned <c>$HOME</c>, and one into the repository to show it ran. On the base
/// commit the restore ran on the host and the markers land in the home: this row fails there. The design-time build of the
/// workspace load still runs repository targets on the host (the accepted residual of #1369); the consumer's code is gated on
/// <c>MSBuildIsRestoring</c>, so only the restore's own run is measured. The helpers are shared with
/// <c>SandboxedRestoreRunnerTests</c>.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class RestoreLeavesNoHostMarkerTests : IDisposable
{
    /// <summary>
    /// The markers the consumer's restore-time code writes into <c>$HOME</c>.
    /// </summary>
    internal static readonly string[] HomeMarkers = ["initial.marker", "hook.marker"];

    /// <summary>
    /// The markers it writes into its own project directory: proof that the code ran.
    /// </summary>
    internal static readonly string[] RanMarkers = ["initial.ran", "hook.ran"];

    internal const string PackageId = "Fixture.Local";

    internal const string PackageVersion = "1.0.0";

    private readonly TempDirectory _temp = new();

    // The child's TMPDIR under /tmp: beside the test-owned HOME the gate admits no other place (#1422), and a folder under
    // the HOME would show in its tree.
    private readonly TempDirectory _systemTemp = TempDirectory.UnderSystemTemp();

    public void Dispose()
    {
        _systemTemp.Dispose();
        _temp.Dispose();
    }

    /// <summary>
    /// The consumer project <c>App/App.csproj</c> under <paramref name="repository"/>, with a repository nuget.config whose
    /// only source is the folder <c>feed</c> beside it. Its <c>InitialTargets</c> Exec and a target hooked on the restore write
    /// the markers (<see cref="HomeMarkers"/> into <c>$(HOME)</c>, <see cref="RanMarkers"/> into the project directory) while
    /// <c>MSBuildIsRestoring</c>; a home write that fails only warns. The hook's marker holds the NuGet folders the restore saw:
    /// NUGET_PACKAGES, NUGET_FALLBACK_PACKAGES and NUGET_HTTP_CACHE_PATH, separated by <c>|</c> (#1369 S3).
    /// With <paramref name="withPackage"/> it references <see cref="PackageId"/>, which <see cref="Feed"/> provides.
    /// </summary>
    internal static string Consumer(string repository, bool withPackage)
    {
        _ = Directory.CreateDirectory(Path.Combine(repository, "feed"));
        File.WriteAllText(Path.Combine(repository, "nuget.config"), "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n    <add key=\"local\" value=\"feed\" />\n  </packageSources>\n</configuration>\n");
        string reference = withPackage ? $"  <ItemGroup>\n    <PackageReference Include=\"{PackageId}\" Version=\"{PackageVersion}\" />\n  </ItemGroup>\n" : string.Empty;
        string project = "<Project Sdk=\"Microsoft.NET.Sdk\" InitialTargets=\"PlantInitial\">\n"
            + "  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n"
            + reference
            + "  <Target Name=\"PlantInitial\" Condition=\"'$(MSBuildIsRestoring)' == 'true'\">\n"
            + "    <Exec Command=\"echo ran &gt; &quot;$(MSBuildProjectDirectory)/initial.ran&quot;\" />\n"
            + "    <Exec ContinueOnError=\"true\" Command=\"echo planted &gt; &quot;$(HOME)/initial.marker&quot;\" />\n"
            + "  </Target>\n"
            + "  <Target Name=\"PlantHook\" BeforeTargets=\"Restore;_GenerateRestoreGraphProjectEntry\">\n"
            + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/hook.ran\" Lines=\"$(NUGET_PACKAGES)|$(NUGET_FALLBACK_PACKAGES)|$(NUGET_HTTP_CACHE_PATH)\" Overwrite=\"true\" />\n"
            + "    <Exec ContinueOnError=\"true\" Command=\"echo planted &gt; &quot;$(HOME)/hook.marker&quot;\" />\n"
            + "  </Target>\n"
            + "</Project>\n";
        string directory = Directory.CreateDirectory(Path.Combine(repository, "App")).FullName;
        string path = Path.Combine(directory, "App.csproj");
        File.WriteAllText(path, project);
        File.WriteAllText(Path.Combine(directory, "architecture.yaml"), "version: 1\nrules: []\n");
        return path;
    }

    /// <summary>
    /// Writes the package <see cref="PackageId"/> (a nuspec and an empty <c>lib</c> folder) into the consumer's feed folder and
    /// returns its path.
    /// </summary>
    internal static string Feed(string repository)
    {
        string package = Path.Combine(repository, "feed", PackageId.ToLowerInvariant() + "." + PackageVersion + ".nupkg");
        using ZipArchive archive = ZipFile.Open(package, ZipArchiveMode.Create);
        using (StreamWriter nuspec = new(archive.CreateEntry(PackageId + ".nuspec").Open()))
        {
            nuspec.Write($"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">\n  <metadata>\n    <id>{PackageId}</id>\n    <version>{PackageVersion}</version>\n    <authors>sy11a</authors>\n    <description>A restore fixture.</description>\n  </metadata>\n</package>\n");
        }

        _ = archive.CreateEntry("lib/netstandard2.0/_._");
        return package;
    }

    /// <summary>
    /// Every path under <paramref name="root"/>, relative and sorted.
    /// </summary>
    internal static List<string> Tree(string root)
        => [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p)).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The tree of <paramref name="home"/> after the gate's own host packages root probe has run on it (#1369 S3). The load's
    /// decision (<c>RestoreRunner.DecideAsync</c>) starts <see cref="HostPackagesRoot"/> -
    /// <c>dotnet nuget locals global-packages --list</c>, on the host, unsandboxed, outside any repository, in the gate's allowlisted environment - before any sandbox
    /// is planned, and that trusted dotnet writes into the home it is given: <c>.cache/deviceid</c>,
    /// <c>.local/share/NuGet/Migrations</c>, <c>.dotnet/corefx</c> and, in a cold home, the first-run sentinels and a
    /// NuGet.Config. Those are not the sandboxed restore's writes, so the rows take their 'before' snapshot here: after the same
    /// probe, started with HostPackagesRoot's own start info, <paramref name="probeWords"/> set over it (the words a child
    /// tool's probe sees that this process's environment does not hold). The load's own probe then finds that home and writes
    /// nothing new, and the restore's plan sees the home it sees without this run (the load's probe ran before the plan).
    /// </summary>
    internal static async Task<List<string>> TreeAfterTheHostProbeAsync(string home, IReadOnlyDictionary<string, string> probeWords)
    {
        using TempDirectory outside = new();
        ProcessStartInfo probe = HostPackagesRoot.CreateStartInfo(outside.Path, DotnetHost.Resolve());
        foreach ((string name, string value) in probeWords)
        {
            probe.Environment[name] = value;
        }

        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(probe, "the host packages root probe", TierTimeout.CommandBound, TestContext.Current.CancellationToken);
        Assert.True(exitCode is 0, "the host packages root probe failed: " + output + error);
        return Tree(home);
    }

    // A warm home is left exactly as it was; a cold one (a fresh, empty $HOME: no first-use sentinels, no user NuGet.Config)
    // restores all the same and gains nothing outside ~/.dotnet and ~/.nuget (#1369, the S2 test round's MAJOR: on its base
    // commit the cold home's restore failed on the read-only home). Since #1369 S3 the gate resolves the host's packages root
    // on the host (`dotnet nuget locals`) and creates a missing one, ~/.nuget/packages, for its read-only bind
    // (AssertColdHomeGainedOnlyNuGetAndDotnet); that probe's own writes into the home are in the 'before' snapshot
    // (TreeAfterTheHostProbeAsync, with the words the tool child's probe sees: its HOME and TMPDIR, and the three that
    // ChildProcess and CommandRunner give every child, all on the gate's allowlist; the allowlist drops XDG_CACHE_HOME).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheRestoreTimeCodeOfAConsumer_LeavesNoMarkerInTheHomeAsync(bool warm)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox is Linux only (decision 0009)");
        string fresh = Directory.CreateDirectory(_temp.Combine("home")).FullName;
        string home = warm ? OfflineConsumer.WarmHome(fresh, DotnetHost.Resolve()) : fresh;
        string project = Consumer(_temp.Combine("repo"), withPackage: false);
        Dictionary<string, string> probeWords = new(StringComparer.Ordinal)
        {
            ["HOME"] = home,
            ["TMPDIR"] = _systemTemp.Path,
            ["DOTNET_NOLOGO"] = "1",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1",
        };
        List<string> homeBefore = await TreeAfterTheHostProbeAsync(home, probeWords);
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["HOME"] = home,
            ["XDG_CACHE_HOME"] = Directory.CreateDirectory(_temp.Combine("cache")).FullName,
            ["TMPDIR"] = _systemTemp.Path,
        };

        CommandRun run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "debt", project], Path.GetDirectoryName(project)!, environment, TestContext.Current.CancellationToken);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.NotEmpty(RanMarkers);
        Assert.All(RanMarkers, marker => Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(project)!, marker)), "the restore-time code did not run: " + marker + Environment.NewLine + run.Describe()));
        Assert.NotEmpty(HomeMarkers);
        Assert.All(HomeMarkers, marker => Assert.False(File.Exists(Path.Combine(home, marker)), "the restore wrote the home: " + marker));
        if (warm)
        {
            Assert.Equal(homeBefore, Tree(home));
        }
        else
        {
            AssertColdHomeGainedOnlyNuGetAndDotnet(home, homeBefore);
        }
    }

    /// <summary>
    /// A cold home after a sandboxed restore (#1369 S3): it holds <c>.dotnet</c> and <c>.nuget</c>, and every entry it gained
    /// since <paramref name="before"/> (its tree after the host probe, <see cref="TreeAfterTheHostProbeAsync"/>) lies in them -
    /// the mount points of the per-run throwaways and the host packages root the gate created empty for its read-only bind -
    /// and the host packages root holds no package: the restore downloaded into the run's own folder.
    /// </summary>
    internal static void AssertColdHomeGainedOnlyNuGetAndDotnet(string home, List<string> before)
    {
        List<string> tree = Tree(home);
        Assert.Contains(".dotnet", tree, StringComparer.Ordinal);
        Assert.Contains(".nuget", tree, StringComparer.Ordinal);
        Assert.DoesNotContain(tree.Except(before, StringComparer.Ordinal), entry =>
            entry is not (".dotnet" or ".nuget") && !entry.StartsWith(".dotnet" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !entry.StartsWith(".nuget" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        string hostRoot = Path.Combine(home, ".nuget", "packages");
        Assert.True(!Directory.Exists(hostRoot) || !Directory.EnumerateFileSystemEntries(hostRoot).Any(), "the restore wrote a package into the host packages root " + hostRoot);
    }
}
