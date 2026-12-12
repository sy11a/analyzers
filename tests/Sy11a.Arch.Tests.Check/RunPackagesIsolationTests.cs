using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Sy11a.Arch.Cli;
using Sy11a.Gate;
using static Sy11a.Arch.Tests.OfflineConsumer;

namespace Sy11a.Arch.Tests;

/// <summary>
/// #1369 S3, residual (2) of #1369 closed: each load restores into a packages folder of its own (<see cref="ToolPackages.RunFolder"/>,
/// under TMPDIR) that the loader deletes once the load is done (<see cref="SolutionLoader"/>'s finally), so nothing one
/// repository's restore writes there reaches another repository's load. The cross-repository plant: repository A's restore-time
/// Exec copies a forged <c>fixture.shared/1.0.0</c> (a <c>.nupkg.metadata</c>, which makes NuGet take the package as already
/// extracted, its nuspec, and <c>build/Fixture.Shared.targets</c>, whose InitialTargets write <c>planted.marker</c> into
/// <c>$(MSBuildProjectDirectory)</c>) into <c>$(NUGET_PACKAGES)</c>; repository B references a genuine Fixture.Shared 1.0.0 from
/// its own local feed. The rows run the real restore and load child under a real bwrap, in this process, under a test-owned
/// <c>HOME</c>, <c>XDG_CACHE_HOME</c> and <c>TMPDIR</c> with <c>NUGET_PACKAGES</c> cleared (the host root is the test home's
/// <c>~/.nuget/packages</c>); the environment is process wide, so the class runs in the non-parallel environment collection and
/// puts every variable back. Linux only (decision 0009); a host without a usable bwrap skips. On the base commit every load
/// restored into the one gate-owned <c>$XDG_CACHE_HOME/sy11a-arch/packages</c>: A's write landed there, B's restore skipped the
/// package, and B's load child imported the planted targets.
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class RunPackagesIsolationTests : IDisposable
{
    private const string SharedId = "Fixture.Shared";

    private const string SharedVersion = "1.0.0";

    private const string SourcesOnlyConfig = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n    <add key=\"local\" value=\"feed\" />\n  </packageSources>\n</configuration>\n";

    // A restore-time target that records the NUGET_PACKAGES the restore saw into the project directory.
    private const string RecordPackagesTarget =
        "  <Target Name=\"RecordPackages\" BeforeTargets=\"Restore;_GenerateRestoreGraphProjectEntry\" Condition=\"'$(MSBuildIsRestoring)' == 'true'\">\n"
        + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/packages.seen\" Lines=\"$(NUGET_PACKAGES)\" Overwrite=\"true\" />\n"
        + "  </Target>\n";

    private readonly WarmHomeEnvironment _environment = new("NUGET_PACKAGES");

    public RunPackagesIsolationTests() => Environment.SetEnvironmentVariable("NUGET_PACKAGES", value: null);

    public void Dispose() => _environment.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private TempDirectory Temp => _environment.Temp;

    private static string SharedFolder => Path.Combine(SharedId.ToLowerInvariant(), SharedVersion);

    // The load of `project` in repository `repository`, as `check` runs it, with the tool assembly of this build.
    private static async Task<LoadOutcome> LoadAsync(string project, string repository)
    {
        using IDisposable tool = LoadChildProcess.UseToolAssembly(ArchTool.ToolPath);
        return await SolutionLoader.LoadAsync(project, Path.GetDirectoryName(project)!, repository, globalProperties: null, workspace: null, Token);
    }

    private static void AssertLoaded(LoadOutcome outcome, string what)
        => Assert.True(outcome is LoadOutcome.Ok, what + " did not load: " + (outcome as LoadOutcome.Failed)?.Reason);

    // The NUGET_PACKAGES A's restore recorded: the run's own folder under the resolved TMPDIR, gone after the load.
    private async Task AssertRecordedRunFolderIsGoneAsync(string projectDirectory)
    {
        string seen = (await File.ReadAllTextAsync(Path.Combine(projectDirectory, "packages.seen"), Token)).Trim();
        Assert.StartsWith(Path.Combine(PathHelper.ResolveFinal(_environment.Tmp) ?? _environment.Tmp, "sy11a-arch-packages-"), seen, StringComparison.Ordinal);
        Assert.False(Directory.Exists(seen), "the run's packages folder outlived the load: " + seen);
        Assert.Empty(Directory.EnumerateDirectories(_environment.Tmp, "sy11a-arch-packages-*"));
    }

    // THE plant: A's restore writes the forged package into its NUGET_PACKAGES; B, loaded after A, has no marker and its lock
    // file holds the genuine package from B's own feed (its hash, no build/ targets). On the base commit A's write landed in the
    // shared folder, B's restore took the planted package as installed, and B's load child ran its targets: the marker.
    [Fact]
    public async Task ARestoreTimePlantOfOneRepository_NeverReachesTheLoadOfAnotherAsync()
    {
        string first = Temp.Combine("repo-a");
        string second = Temp.Combine("repo-b");
        await RestoreSandboxHost.SkipUnlessSandboxAsync(first);
        string planter = PlanterRepository(first);
        (string victim, string genuineHash) = VictimRepository(second);

        LoadOutcome planted = await LoadAsync(planter, first);
        LoadOutcome outcome = await LoadAsync(victim, second);

        string victimDirectory = Path.GetDirectoryName(victim)!;
        AssertLoaded(planted, "the planting repository");
        AssertLoaded(outcome, "the victim repository");
        await AssertRecordedRunFolderIsGoneAsync(Path.GetDirectoryName(planter)!);
        Assert.False(File.Exists(Path.Combine(victimDirectory, "planted.marker")), "the planted targets of another repository's restore ran in this load");
        using JsonDocument assets = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(victimDirectory, "obj", "project.assets.json"), Token));
        JsonElement library = assets.RootElement.GetProperty("libraries").GetProperty(SharedId + "/" + SharedVersion);
        Assert.Equal(genuineHash, library.GetProperty("sha512").GetString(), StringComparer.Ordinal);
        Assert.DoesNotContain(library.GetProperty("files").EnumerateArray(), file => (file.GetString() ?? string.Empty).StartsWith("build/", StringComparison.Ordinal));
    }

    // SolutionLoader's finally: a load whose restore fails deletes the run's packages folder all the same. The restore-time
    // target records the folder, then fails the restore. On the base commit there was no run folder: the recorded
    // NUGET_PACKAGES was the persistent gate-owned folder, which stayed.
    [Fact]
    public async Task ALoadWhoseRestoreFails_StillDeletesTheRunFolderAsync()
    {
        string repository = Temp.Combine("repo");
        await RestoreSandboxHost.SkipUnlessSandboxAsync(repository);
        string failing = RecordPackagesTarget.Replace("  </Target>\n", "    <Error Text=\"the planted restore failure\" />\n  </Target>\n", StringComparison.Ordinal);
        string project = App(repository, failing);

        LoadOutcome outcome = await LoadAsync(project, repository);

        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(outcome);
        Assert.Equal(LoadOutcome.LoadRuleId, failure.RuleId);
        Assert.Contains("the planted restore failure", failure.Reason, StringComparison.Ordinal);
        await AssertRecordedRunFolderIsGoneAsync(Path.GetDirectoryName(project)!);
    }

    // Repository A: `App/App.csproj`, whose restore-time Exec copies the forged package under `plant/` into $(NUGET_PACKAGES)
    // and records that folder. An Exec that fails fails the restore, so A's load passing proves the copy happened. The forged
    // folder carries the nuspec too: NuGet reads a package it takes as extracted from its folder's nuspec and file list.
    private string PlanterRepository(string repository)
    {
        string plant = Path.Combine(repository, "plant", SharedFolder);
        _ = Temp.WriteFile(Path.Combine(plant, ".nupkg.metadata"), "{\n  \"version\": 2,\n  \"contentHash\": \"cGxhbnRlZA==\",\n  \"source\": null\n}\n");
        _ = Temp.WriteFile(Path.Combine(plant, SharedId.ToLowerInvariant() + ".nuspec"), Nuspec("The planted package."));
        _ = Temp.WriteFile(Path.Combine(plant, "lib", "netstandard2.0", "_._"), string.Empty);
        _ = Temp.WriteFile(
            Path.Combine(plant, "build", SharedId + ".targets"),
            "<Project InitialTargets=\"SharedPlanted\">\n  <Target Name=\"SharedPlanted\">\n    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/planted.marker\" Lines=\"planted\" Overwrite=\"true\" />\n  </Target>\n</Project>\n");
        _ = Directory.CreateDirectory(Path.Combine(repository, "feed"));
        File.WriteAllText(Path.Combine(repository, "nuget.config"), SourcesOnlyConfig);
        string copy = RecordPackagesTarget.Replace(
            "  </Target>\n",
            "    <Exec Command=\"mkdir -p &quot;$(NUGET_PACKAGES)&quot; &amp;&amp; cp -R &quot;$(MSBuildProjectDirectory)/../plant/" + SharedId.ToLowerInvariant() + "&quot; &quot;$(NUGET_PACKAGES)/&quot;\" />\n  </Target>\n",
            StringComparison.Ordinal);
        return App(repository, copy);
    }

    // Repository B: `App/App.csproj` referencing Fixture.Shared 1.0.0 from its own feed, which holds the genuine package (a lib
    // placeholder and no build/ targets). Answers the project and the genuine package's sha512 as NuGet records it.
    private (string Project, string Sha512) VictimRepository(string repository)
    {
        string feed = Directory.CreateDirectory(Path.Combine(repository, "feed")).FullName;
        string package = Path.Combine(feed, SharedId.ToLowerInvariant() + "." + SharedVersion + ".nupkg");
        using (ZipArchive archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            using (StreamWriter nuspec = new(archive.CreateEntry(SharedId + ".nuspec").Open()))
            {
                nuspec.Write(Nuspec("The genuine package."));
            }

            _ = archive.CreateEntry("lib/netstandard2.0/_._");
        }

        File.WriteAllText(Path.Combine(repository, "nuget.config"), SourcesOnlyConfig);
        string reference = $"  <ItemGroup>\n    <PackageReference Include=\"{SharedId}\" Version=\"{SharedVersion}\" />\n  </ItemGroup>\n";
        string project = App(repository, reference);
        return (project, Convert.ToBase64String(SHA512.HashData(File.ReadAllBytes(package))));
    }

    private static string Nuspec(string description)
        => $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">\n  <metadata>\n    <id>{SharedId}</id>\n    <version>{SharedVersion}</version>\n    <authors>sy11a</authors>\n    <description>{description}</description>\n  </metadata>\n</package>\n";

    // `App/App.csproj` under `repository` with `body` in its project file, and one source file; answers the project file.
    private string App(string repository, string body)
    {
        _ = Temp.WriteFile(Path.Combine(repository, "App", "Thing.cs"), "namespace App\n{\n    public class Thing\n    {\n    }\n}\n");
        return Temp.WriteFile(Path.Combine(repository, "App", "App.csproj"), Project(body));
    }
}
