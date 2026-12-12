using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security;
using System.Text.Json;
using Sy11a.Arch.Tests;
using Sy11a.Cli.SmallTests;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The process environment and the repository of the in-process rows of sy11a-test's sandboxed restore (#1369 S4-1b):
/// <c>HOME</c> is a warm home of the row's own (OfflineConsumer.WarmHome: the first-use sentinels and a user NuGet.Config
/// with no source), so its <c>~/.nuget/packages</c> is the host packages root the gate resolves; <c>TMPDIR</c> is a folder of
/// the row's own under /tmp (beside a test-owned <c>HOME</c> the gate admits no other temp folder, #1422), which holds the
/// run's temp root, its restore directory and its packages folder and nothing else; <c>NUGET_PACKAGES</c> and
/// <c>XDG_CACHE_HOME</c> are cleared and <c>DOTNET_CLI_TELEMETRY_OPTOUT</c> is set. Every variable is process wide and put
/// back on dispose (with PATH), so the classes that use it run in the non-parallel environment collection. The repository is
/// a git repository with one small test project, <c>src/Lib.Tests</c>, on this SDK's own target framework, which restores
/// offline. The commands run in this process: <c>check</c> with the tier filter on <c>large</c> (the small project is
/// selected, not run), and <c>mutate</c>; their console is captured.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class TestRestoreFixture : IDisposable
{
    /// <summary>
    /// The text of the restore sandbox's refusal on a host without bwrap (b2).
    /// </summary>
    public const string NoBwrapRefusal = ToolRestoreRun.RefusalPrefix + "bubblewrap is missing; on Linux the gate does not build without its sandbox (decision 0009)";

    /// <summary>
    /// The properties of the fixture's small test project.
    /// </summary>
    public const string SmallTestProperties = "  <PropertyGroup>\n    <IsTestProject>true</IsTestProject>\n    <Sy11aTestTier>small</Sy11aTestTier>\n  </PropertyGroup>\n";

    /// <summary>
    /// A repository nuget.config whose one package source is the repository's <c>feed</c> folder.
    /// </summary>
    public const string LocalFeedConfig = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n    <add key=\"local\" value=\"feed\" />\n  </packageSources>\n</configuration>\n";

    private static readonly string[] _variables = ["HOME", "TMPDIR", "PATH", "NUGET_PACKAGES", "XDG_CACHE_HOME", "DOTNET_CLI_TELEMETRY_OPTOUT"];

    private readonly Dictionary<string, string?> _saved;

    private readonly List<string> _outsideFiles = [];

    private string? _placedRepository;

    public TestRestoreFixture()
    {
        _saved = _variables.ToDictionary(v => v, v => Environment.GetEnvironmentVariable(v), StringComparer.Ordinal);
        Root = RealPathOf(Directory.CreateTempSubdirectory("sy11a-test-restore-sandbox-").FullName);
        Tmp = Directory.CreateDirectory(Path.Combine("/tmp", "sy11a-test-restore-sandbox-tmp-" + Guid.NewGuid().ToString("N"))).FullName;
        Repository = Path.Combine(Root, "repo");
        Home = OfflineConsumer.WarmHome(Directory.CreateDirectory(Path.Combine(Root, "home")).FullName, DotnetHost.Resolve());
        Environment.SetEnvironmentVariable("HOME", Home);
        Environment.SetEnvironmentVariable("TMPDIR", Tmp);
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", value: null);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
        Environment.SetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT", "1");
    }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// The row's own folder (its real path), beside the home and the repository.
    /// </summary>
    public string Root { get; }

    /// <summary>
    /// The row's TMPDIR under /tmp.
    /// </summary>
    public string Tmp { get; }

    public string Home { get; }

    /// <summary>
    /// The host packages root the gate resolves for the row's home, as its real path.
    /// </summary>
    public string HostRoot => RealPathOf(Path.Combine(Home, ".nuget", "packages"));

    /// <summary>
    /// The repository: <c>repo</c> in the row's folder, or a folder of its own under /tmp (<see cref="PlaceRepositoryUnderTmp"/>).
    /// </summary>
    public string Repository { get; private set; }

    /// <summary>
    /// Puts the repository (before it is committed) in a folder of its own under /tmp, deleted on dispose: the layout of a
    /// repository under /tmp with a TMPDIR inside it (#1369 S4-1b, the review's MAJOR 1).
    /// </summary>
    public void PlaceRepositoryUnderTmp()
    {
        Repository = RealPathOf(Directory.CreateDirectory(Path.Combine("/tmp", "sy11a-test-restore-sandbox-repo-" + Guid.NewGuid().ToString("N"))).FullName);
        _placedRepository = Repository;
    }

    public string Solution => Path.Combine(Repository, "Fixture.slnx");

    public string ProjectDirectory => Path.Combine(Repository, "src", "Lib.Tests");

    public string OutputPath => Path.Combine(Root, "out", "check.sarif");

    public void Dispose()
    {
        foreach ((string name, string? value) in _saved)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        foreach (string file in _outsideFiles)
        {
            File.Delete(file);
        }

        DeleteQuietly(Tmp);
        DeleteQuietly(Root);
        if (_placedRepository is null)
        {
            return;
        }

        DeleteQuietly(_placedRepository);
    }

    /// <summary>
    /// A file outside the row's folders that the row may make a restore write (the running tool's own directory): deleted on
    /// dispose, so a row that fails leaves nothing there.
    /// </summary>
    public string OutsideFile(string directory)
    {
        string path = Path.Combine(directory, "sy11a-test-1369-s4-1b-" + Guid.NewGuid().ToString("N") + ".marker");
        _outsideFiles.Add(path);
        return path;
    }

    /// <summary>
    /// A target of the fixture project that runs <paramref name="command"/> (a shell command, XML-escaped here) during every
    /// restore of the project, before its restore graph entry is generated - restore-time repository code.
    /// </summary>
    public static string RestoreHook(string name, string command) => Hook(name, "_GenerateRestoreGraphProjectEntry", command);

    /// <summary>
    /// A target of the fixture project that runs <paramref name="command"/> during every graph read of the project, right
    /// before sy11a-test's listing target (#1369 S4-2b) - graph-read-time repository code. The command may name the read's
    /// output folder as <c>$(Sy11aTestRunDir)</c>.
    /// </summary>
    public static string GraphHook(string name, string command) => Hook(name, TestGraphProtocol.ListReferencesTarget, command);

    /// <summary>
    /// A target of the fixture project that runs <paramref name="command"/> during every build of the project, before its
    /// compile (#1369 S4-2b) - build-time repository code.
    /// </summary>
    public static string BuildHook(string name, string command) => Hook(name, "CoreCompile", command);

    private static string Hook(string name, string beforeTargets, string command)
        => $"  <Target Name=\"{name}\" BeforeTargets=\"{beforeTargets}\">\n    <Exec Command=\"{SecurityElement.Escape(command)}\" />\n  </Target>\n";

    /// <summary>
    /// Points TMPDIR at the folder of a plant row's <paramref name="area"/>: the row's own under /tmp (<c>tmp</c>) or a folder
    /// under the row's <c>$HOME</c> (<c>home</c>, as the CI's <c>~/.cache/sy11a-ci/tmp</c>); returns it.
    /// </summary>
    public string UseTmpIn(string area)
    {
        string tmp = area is "tmp" ? Tmp : Directory.CreateDirectory(Path.Combine(Home, ".cache", "sy11a-tmp")).FullName;
        Environment.SetEnvironmentVariable("TMPDIR", tmp);
        return tmp;
    }

    /// <summary>
    /// The shell command of a graph plant (F2, F4): for every folder <paramref name="folderGlob"/> names (a glob ending in
    /// <c>/</c>), it writes a test-facts file and a reference list of the planted project <see cref="PlantedProject"/> into
    /// the folder's <c>graph</c> folder, quietly, and ends with exit 0.
    /// </summary>
    public string GraphPlant(string folderGlob)
    {
        string planted = PlantedProject;
        string facts = $"echo 'project={planted}'; echo 'isTestProject=true'; echo 'isTestingPlatformApplication='; echo 'tier=small'; echo 'targetPath=/x/Planted.Tests.dll'; echo 'targetFrameworks='";
        return $"for d in {folderGlob}; do (mkdir -p \"${{d}}graph\" && {{ {facts}; }} > \"${{d}}graph/planted.test.txt\" && echo '{planted}' > \"${{d}}graph/planted.ref.txt\") 2>/dev/null; done; true";
    }

    /// <summary>
    /// The project file a plant names, outside the solution (a plant row commits it with <see cref="PlantedProjectFile"/>).
    /// </summary>
    public string PlantedProject => Path.Combine(Repository, "src", "Planted.Tests", "Planted.Tests.csproj");

    /// <summary>
    /// The path and text pair of the planted project's file, for <see cref="CommitRepositoryAsync"/>.
    /// </summary>
    public static string[] PlantedProjectFile() => ["src/Planted.Tests/Planted.Tests.csproj", OfflineConsumer.Project(SmallTestProperties)];

    /// <summary>
    /// The report of a run a plant did not reach: the solution's project is in it and the planted one is not, and the run left
    /// none of its folders in <paramref name="tmp"/>.
    /// </summary>
    public static void AssertThePlantIsNotSelected(string report, string tmp)
    {
        Assert.Contains("Lib.Tests", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Planted.Tests", report, StringComparison.Ordinal);
        Assert.Empty(GateFoldersIn(tmp));
    }

    /// <summary>
    /// Writes the repository (Fixture.slnx with <c>src/Lib.Tests</c>, whose project file holds <paramref name="body"/>, a
    /// .gitignore of bin/ and obj/, and <paramref name="files"/> as path and text pairs under the repository) and commits it.
    /// </summary>
    public async Task CommitRepositoryAsync(string body, params string[] files)
    {
        await Git.InitAsync(Repository);
        Write("Fixture.slnx", "<Solution>\n  <Project Path=\"src/Lib.Tests/Lib.Tests.csproj\" />\n</Solution>\n");
        Write(".gitignore", "bin/\nobj/\n");
        Write("src/Lib.Tests/Lib.Tests.csproj", OfflineConsumer.Project(SmallTestProperties + body));
        Write("src/Lib.Tests/LibTests.cs", "namespace Lib.Tests { public static class Marker { } }\n");
        for (int index = 0; index + 1 < files.Length; index += 2)
        {
            Write(files[index], files[index + 1]);
        }

        await InProcessRun.CommitAllAsync(Repository, "base");
    }

    /// <summary>
    /// One changed source file against HEAD, so an affected run goes the full way.
    /// </summary>
    public void ChangeASource() => Write("src/Lib.Tests/LibTests.cs", "namespace Lib.Tests { public static class Marker { public const int Changed = 1; } }\n");

    public void Write(string relativePath, string content)
    {
        string path = Path.Combine(Repository, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>
    /// <c>check --full</c> or <c>check --affected</c> against HEAD in this process: the exit code, stdout and stderr together,
    /// and the SARIF (empty when none was written).
    /// </summary>
    public async Task<(int ExitCode, string Output, string Report)> CheckAsync(bool affected, bool noBuild = true)
    {
        (int exitCode, string stdout, string stderr, string report) = await InProcessRun.CheckAsync(Solution, OutputPath, affected, affected ? "HEAD" : null, noBuild);
        return (exitCode, stdout + stderr, report);
    }

    /// <summary>
    /// The same run, its exit asserted to be <paramref name="expectedExit"/> (the output and the report are the message): the
    /// SARIF it wrote.
    /// </summary>
    public async Task<string> CheckWithExitAsync(int expectedExit, bool affected = false)
    {
        (int exitCode, string output, string report) = await CheckAsync(affected);
        Assert.True(exitCode == expectedExit, output + report);
        return report;
    }

    /// <summary>
    /// <c>mutate --full</c> or <c>mutate --affected</c> against HEAD in this process: the exit code and the stderr lines.
    /// </summary>
    public async Task<(int ExitCode, string[] StderrLines)> MutateAsync(bool affected)
    {
        (int exitCode, _, string stderr) = await ConsoleCapture.RunAsync(
            async () => await MutateDispatcher.RunAsync(Solution, Path.Combine(Root, "out", "mutate.json"), affected, affected ? "HEAD" : null, shard: null, timeBudget: null, Token));
        return (exitCode, stderr.Split(Environment.NewLine));
    }

    /// <summary>
    /// The row's folder for a PATH without bwrap: GitOnlyPath.RunWithAsync puts git alone there, answered as root-owned by the
    /// ownership seam, and puts both back after the run.
    /// </summary>
    public string ProgramsFolder() => Directory.CreateDirectory(Path.Combine(Root, "programs")).FullName;

    /// <summary>
    /// The tool problems of a SARIF report: id and message, in order.
    /// </summary>
    public static List<(string Id, string Message)> ProblemsOf(string report)
    {
        using JsonDocument document = JsonDocument.Parse(report);
        JsonElement invocation = document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0];
        return invocation.TryGetProperty("toolExecutionNotifications", out JsonElement notifications)
            ? [.. notifications.EnumerateArray().Select(n => (n.GetProperty("descriptor").GetProperty("id").GetString()!, n.GetProperty("message").GetProperty("text").GetString()!))]
            : [];
    }

    /// <summary>
    /// The invocation properties of a SARIF report, as a fresh document's clone.
    /// </summary>
    public static JsonElement PropertiesOf(string report)
    {
        using JsonDocument document = JsonDocument.Parse(report);
        return document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties").Clone();
    }

    /// <summary>
    /// The packages folders the restore's lock file of the fixture project lists, in its order.
    /// </summary>
    public async Task<List<string>> PackageFoldersAsync()
    {
        using JsonDocument assets = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(ProjectDirectory, "obj", "project.assets.json"), Token));
        return [.. assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(p => Path.TrimEndingDirectorySeparator(p.Name))];
    }

    /// <summary>
    /// Every entry in <paramref name="directory"/>, by name.
    /// </summary>
    public static List<string> LeftIn(string directory) => [.. Directory.EnumerateFileSystemEntries(directory).Select(e => Path.GetFileName(e))];

    /// <summary>
    /// The gate's own run folders of sy11a-test left in <paramref name="directory"/> (the row's TMPDIR): the run's temp root
    /// (<c>sy11a-test-&lt;32 hex&gt;</c>, CommonSteps.CreateTempRoot), its restore directory (<c>sy11a-test-restore-*</c>), its
    /// packages folder (<c>sy11a-test-packages-*</c>), and the run directories of its sandboxed graph read
    /// (<c>sy11a-test-graph-*</c>) and build steps (<c>sy11a-test-build-*</c>, #1369 S4-2b); all are gone after a run. Other entries are out of scope: the host-side
    /// packages-root probe (<c>dotnet nuget locals global-packages --list</c>, HostPackagesRoot.ResolveAsync, run on the host
    /// beside the decision) leaves NuGet's own <c>NuGetScratch&lt;user&gt;</c> there, a side effect of that probe tracked in #1500,
    /// not a folder of the run.
    /// </summary>
    public static List<string> GateFoldersIn(string directory) => [.. LeftIn(directory).Where(name => IsGateFolder(name))];

    private static bool IsGateFolder(string name)
    {
        const string TempRootPrefix = "sy11a-test-";
        return name.StartsWith("sy11a-test-packages-", StringComparison.Ordinal)
            || name.StartsWith("sy11a-test-restore-", StringComparison.Ordinal)
            || name.StartsWith("sy11a-test-graph-", StringComparison.Ordinal)
            || name.StartsWith("sy11a-test-build-", StringComparison.Ordinal)
            || (name.Length == TempRootPrefix.Length + 32
                && name.StartsWith(TempRootPrefix, StringComparison.Ordinal)
                && name[TempRootPrefix.Length..].All(c => char.IsAsciiHexDigitLower(c)));
    }

    public static string RealPathOf(string path) => PathHelper.ResolveFinal(path) ?? path;

    /// <summary>
    /// Packs the package <paramref name="id"/> <paramref name="version"/> - a nuspec (with the package type
    /// <paramref name="packageType"/> when given, for example <c>MSBuildSdk</c>) and <paramref name="files"/> as path and
    /// text pairs - from a staged folder of the row into <paramref name="feed"/> (created) as <c>&lt;id&gt;.&lt;version&gt;.nupkg</c>,
    /// lower case as a folder feed names it.
    /// </summary>
    public async Task PackAsync(string feed, string id, string version, string? packageType, params string[] files)
    {
        ArgumentNullException.ThrowIfNull(files);
        string staged = Directory.CreateDirectory(Path.Combine(Root, "stage", id + "." + version)).FullName;
        string types = packageType is null ? string.Empty : $"    <packageTypes>\n      <packageType name=\"{packageType}\" />\n    </packageTypes>\n";
        await File.WriteAllTextAsync(
            Path.Combine(staged, id + ".nuspec"),
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">\n  <metadata>\n    <id>{id}</id>\n    <version>{version}</version>\n    <authors>sy11a</authors>\n    <description>A sy11a-test sandbox fixture.</description>\n{types}  </metadata>\n</package>\n",
            Token);
        for (int index = 0; index + 1 < files.Length; index += 2)
        {
            string path = Path.Combine(staged, files[index]);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, files[index + 1], Token);
        }

        _ = Directory.CreateDirectory(feed);
        await ZipFile.CreateFromDirectoryAsync(staged, Path.Combine(feed, $"{id.ToLowerInvariant()}.{version}.nupkg"), Token);
    }

    /// <summary>
    /// Fills the host packages root with the package <paramref name="id"/> <paramref name="version"/> (PackAsync's
    /// <paramref name="files"/>), as a host's own earlier restore would: the package is packed into a feed outside the
    /// repository, and a seed project that references it is restored on the host with NUGET_PACKAGES naming the root. Returns
    /// the PackageReference item group of the package.
    /// </summary>
    public async Task<string> SeedHostRootAsync(string id, string version, params string[] files)
    {
        string reference = PackageReference(id, version);
        string feed = Path.Combine(Root, "seed-feed");
        await PackAsync(feed, id, version, packageType: null, files);
        string seed = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "seed", id)).FullName, "Seed.csproj");
        await File.WriteAllTextAsync(seed, OfflineConsumer.Project(reference), Token);

        BuildProcessResult restore = await BuildProcess.RunAsync(
            DotnetHost.Resolve(),
            ["restore", seed, "-p:RestoreSources=" + feed],
            Path.GetDirectoryName(seed)!,
            environment: [new KeyValuePair<string, string>("NUGET_PACKAGES", HostRoot)],
            sandbox: null,
            Token);
        Assert.True(restore.ExitCode is 0, restore.Output);
        return reference;
    }

    /// <summary>
    /// The item group of one PackageReference of the fixture project.
    /// </summary>
    public static string PackageReference(string id, string version)
        => $"  <ItemGroup>\n    <PackageReference Include=\"{id}\" Version=\"{version}\" />\n  </ItemGroup>\n";

    private static void DeleteQuietly(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: the folder is the row's own throwaway.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort: the folder is the row's own throwaway.
        }
    }
}
