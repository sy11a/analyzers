using System.Runtime.Versioning;
using Sy11a.Arch.Tests;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// #1369 S4-1b: sy11a-test restores the repository under test in the gate's tool restore sandbox (TestRestore over
/// ToolRestoreRun, the path sy11a-arch restores in since S3-1), under the run's one lazy decision (TestSandboxDecision): the
/// real <c>$HOME</c>, the host packages root and the tool's own directory read-only, the repository, a per-run directory and
/// the run's packages folder writable, the run's temp root (owner-only under the resolved TMPDIR) out of reach, and
/// <c>--no-restore</c> on every build. Each row runs <c>check</c> or the restore in this process over the fixture of
/// <see cref="TestRestoreFixture"/> (a home, a TMPDIR and a repository of its own) and skips on a host without a trusted,
/// working bwrap, setpriv, unshare and pasta (RestoreSandboxHost). Linux only (decision 0009). Vacuity: on 3f0d7ebe1 the
/// restore ran on the host into the host's packages root, the temp root was a plain folder under any TMPDIR, and every build
/// restored again: the marker, plant, assets, host-root write and restore-count rows fail there; the warm-root and failed-
/// restore rows pass there by design (a host restore also finds a warm package, and a broken project also fails its restore);
/// the decision and argument rows do not compile there (TestSandboxDecision and HostRestoreAsync do not exist).
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class TestRestoreSandboxTests : IDisposable
{
    private const string WarmPackageId = "Sy11a.Test.Fixture.Warm";

    private const string WarmPackageVersion = "1.0.0";

    private readonly TestRestoreFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string RanMarker => Path.Combine(_fixture.ProjectDirectory, "hook.ran");

    // The fixture committed with `body` in its project file and `files` beside it, on a host that offers the sandbox.
    private async Task ArrangeAsync(string body, params string[] files)
    {
        await _fixture.CommitRepositoryAsync(body, files);
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_fixture.Repository);
    }

    // #1369 S4-1b row 1: restore-time repository code (a hook on the restore graph) writes a marker into $HOME, into the host
    // packages root and into the running tool's own directory, and one into its project to show it ran. After `check --full` and
    // after `check --affected` the run passed, the code ran, and none of the three markers exists. Vacuity: on 3f0d7ebe1 the
    // restore ran on the host and all three markers are written.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreTimeCode_WritesNoMarkerIntoTheHomeTheHostRootOrTheToolDirectoryAsync(bool affected)
    {
        string[] markers = [Path.Combine(_fixture.Home, "hook.marker"), Path.Combine(_fixture.Home, ".nuget", "packages", "hook.marker"), _fixture.OutsideFile(AppContext.BaseDirectory)];
        string plant = string.Concat(markers.Select(m => $"(echo planted > '{m}') 2>/dev/null; "));
        await ArrangeAsync(TestRestoreFixture.RestoreHook("Plant", $"echo ran > '{RanMarker}'; {plant}true"));
        if (affected)
        {
            _fixture.ChangeASource();
        }

        string report = await _fixture.CheckWithExitAsync(0, affected);

        Assert.True(File.Exists(RanMarker), "the restore-time code did not run" + Environment.NewLine + report);
        Assert.NotEmpty(markers);
        Assert.All(markers, marker => Assert.False(File.Exists(marker), "the restore wrote " + marker));
    }

    // #1369 S4-1b row 2, the F2 plant: restore-time code writes a test-facts file and a forged reference list into the graph
    // folder of every `sy11a-test-*` folder it can see under the run's TMPDIR (the run's temp root is one of them on the host).
    // The temp root is not bound into the sandbox (under /tmp the sandbox's own tmpfs hides it, under $HOME the home is
    // read-only and the TMPDIR closed), so the writes fail or land in the sandbox's throwaways: `check --full` selects the
    // solution's project only, never the planted one, for a TMPDIR under /tmp and one under $HOME. Vacuity: on 3f0d7ebe1 the
    // plant lands in the run's graph folder before the graph read and `Planted.Tests` is selected.
    [Theory]
    [InlineData("tmp")]
    [InlineData("home")]
    public async Task APlantIntoTheRunsGraphFolder_ChangesNeitherTheGraphNorTheSelectionAsync(string area)
    {
        string tmp = _fixture.UseTmpIn(area);
        string plant = _fixture.GraphPlant($"'{TestRestoreFixture.RealPathOf(tmp)}'/sy11a-test-*/");
        await ArrangeAsync(TestRestoreFixture.RestoreHook("Plant", plant), TestRestoreFixture.PlantedProjectFile());

        string report = await _fixture.CheckWithExitAsync(0, affected: false);

        TestRestoreFixture.AssertThePlantIsNotSelected(report, tmp);
    }

    // #1369 S4-1b row 3: the restore's lock file names the run's packages folder (`sy11a-test-packages-*`, under the resolved
    // TMPDIR) first and the host packages root second, and after the run nothing is left in the TMPDIR: no temp root, no
    // `sy11a-test-restore-*` and no `sy11a-test-packages-*`. Vacuity: on 3f0d7ebe1 the lock file named the host root alone.
    [Fact]
    public async Task TheAssetsFile_ListsTheRunsPackagesFolderThenTheHostRoot_AndTheRunLeavesNothingInTmpAsync()
    {
        await ArrangeAsync(body: string.Empty);

        _ = await _fixture.CheckWithExitAsync(0, affected: false);

        List<string> folders = await _fixture.PackageFoldersAsync();
        Assert.Equal(2, folders.Count);
        Assert.StartsWith(Path.Combine(TestRestoreFixture.RealPathOf(_fixture.Tmp), "sy11a-test-packages-"), folders[0], StringComparison.Ordinal);
        Assert.Equal(_fixture.HostRoot, folders[1], StringComparer.Ordinal);
        Assert.Empty(TestRestoreFixture.GateFoldersIn(_fixture.Tmp));
    }

    // #1369 S4-1b rows 3 and 11: a restore that itself fails (a project file that does not parse) stays SY-BUILD "the restore
    // failed", exit 2, in `check --full` and `check --affected`, and leaves nothing in the TMPDIR. Vacuity: the SY-BUILD half
    // passes on 3f0d7ebe1 by design (unchanged); there the restore ran on the host.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARestoreThatFails_StaysSyBuild_AndLeavesNothingInTmpAsync(bool affected)
    {
        await ArrangeAsync(body: string.Empty);
        _fixture.Write("src/Lib.Tests/Lib.Tests.csproj", "<Project");

        string report = await _fixture.CheckWithExitAsync(2, affected);

        (string id, string message) = Assert.Single(TestRestoreFixture.ProblemsOf(report));
        Assert.Equal("SY-BUILD", id);
        Assert.StartsWith("the restore failed", message, StringComparison.Ordinal);
        Assert.Empty(TestRestoreFixture.GateFoldersIn(_fixture.Tmp));
    }

    // #1369 S4-1b row 4: the package is warm in the host packages root (a host restore put it there) and the repository's only
    // feed is empty: the sandboxed restore succeeds through the read-only fallback folder, and the host root is left as it was.
    // Vacuity: passes on 3f0d7ebe1 by design (the host restore read the same warm folder); it pins that the read-only fallback
    // serves a warm package.
    [Fact]
    public async Task AWarmHostRoot_ServesThePackageThroughTheFallback_WithAnEmptyFeedAsync()
    {
        await ArrangeAWarmConsumerAsync(otherBody: string.Empty);
        List<string> hostBefore = TreeOf(_fixture.HostRoot);

        _ = await _fixture.CheckWithExitAsync(0, affected: false);

        Assert.Contains(Path.Combine(WarmPackageId.ToLowerInvariant(), WarmPackageVersion), hostBefore, StringComparer.Ordinal);
        Assert.Equal(_fixture.HostRoot, (await _fixture.PackageFoldersAsync())[^1], StringComparer.Ordinal);
        Assert.Equal(hostBefore, TreeOf(_fixture.HostRoot), StringComparer.Ordinal);
    }

    // #1369 S4-1b, the review's MAJOR 2: a `check --full` that BUILDS (`--no-restore`, after the sandboxed restore into the
    // run's packages folder) gives the build NuGet's folder list $(NuGetPackageFolders) = the run folder, then the host root as
    // the fallback; a warm package lies in the fallback, not under $(NuGetPackageRoot) (the run folder). The fixture's build
    // target resolves the warm package over $(NuGetPackageFolders), first folder that has it, the way Sy11a.Lint's
    // _Sy11aLintComputeContentHashes resolves its policy and trusted packages since 53b149a64, and fails the build when no
    // folder has it: the build passes, the package is found in the host root, and $(NuGetPackageRoot) alone - the glob root
    // before 53b149a64 - does not hold it. This is the process row the maintainer chose for MAJOR 2: no existing row runs
    // Sy11a.Lint's hash targets as an MSBuild evaluation. Vacuity: on 3f0d7ebe1 the restore wrote into the host root, so
    // $(NuGetPackageRoot) held the package; with only the run folder searched (the pre-53b149a64 shape) the build fails.
    [Fact]
    public async Task ABuildAfterTheSandboxedRestore_FindsAWarmPackageOverNuGetPackageFoldersAsync()
    {
        string record = Path.Combine(_fixture.ProjectDirectory, "package-folders.txt");
        string package = $"{WarmPackageId.ToLowerInvariant()}/{WarmPackageVersion}/";
        string target = "  <Target Name=\"ResolveWarmPackage\" BeforeTargets=\"CoreCompile\">\n"
            + "    <ItemGroup>\n      <_WarmFolder Include=\"$(NuGetPackageFolders)\" />\n"
            + $"      <_WarmFound Include=\"@(_WarmFolder)\" Condition=\"Exists('%(Identity)/{package}')\" />\n    </ItemGroup>\n"
            + "    <Error Condition=\"'@(_WarmFound)' == ''\" Text=\"fixture: no NuGetPackageFolders entry holds the warm package\" />\n"
            + $"    <WriteLinesToFile File=\"{record}\" Lines=\"root=$(NuGetPackageRoot);root-has-it=$([System.IO.Directory]::Exists('$(NuGetPackageRoot){package}'));@(_WarmFound->'found=%(Identity)')\" Overwrite=\"true\" />\n"
            + "  </Target>\n";
        await ArrangeAWarmConsumerAsync(target);

        (_, string output, string report) = await _fixture.CheckAsync(affected: false, noBuild: false);

        Assert.DoesNotContain(TestRestoreFixture.ProblemsOf(report), problem => problem.Id is "SY-BUILD");
        Assert.Contains("sy11a.buildSeconds", report, StringComparison.Ordinal);
        Assert.True(File.Exists(record), "the fixture's build target did not run" + Environment.NewLine + output);
        string[] lines = await File.ReadAllLinesAsync(record, Token);
        Assert.StartsWith("root=" + Path.Combine(TestRestoreFixture.RealPathOf(_fixture.Tmp), "sy11a-test-packages-"), lines[0], StringComparison.Ordinal);
        Assert.Contains("root-has-it=False", lines, StringComparer.Ordinal);
        string found = Assert.Single(lines, line => line.StartsWith("found=", StringComparison.Ordinal));
        Assert.Equal(_fixture.HostRoot, Path.TrimEndingDirectorySeparator(found["found=".Length..]), StringComparer.Ordinal);
    }

    // #1369 S4-1b row 5: restore-time code that overwrites a file in the host packages root - one the user NuGet.Config's
    // globalPackagesFolder names outside $HOME, so the read-only $HOME does not cover it - gets EROFS and the file stays; the
    // run passes. Vacuity: on 3f0d7ebe1 the restore ran on the host and the overwrite went through.
    [Fact]
    public async Task ARestoreTimeOverwriteOfTheHostRoot_FailsReadOnly_AndTheFileStaysAsync()
    {
        string hostRoot = Directory.CreateDirectory(Path.Combine(_fixture.Root, "host-packages")).FullName;
        string victim = Path.Combine(Directory.CreateDirectory(Path.Combine(hostRoot, "fixture.verified", "1.0.0")).FullName, "analyzer.dll");
        await File.WriteAllTextAsync(victim, "verified analyzer", Token);
        await File.WriteAllTextAsync(
            Path.Combine(_fixture.Home, ".nuget", "NuGet", "NuGet.Config"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n  <config>\n    <add key=\"globalPackagesFolder\" value=\"" + hostRoot + "\" />\n  </config>\n</configuration>\n",
            Token);
        string result = Path.Combine(_fixture.ProjectDirectory, "overwrite.result");
        await ArrangeAsync(TestRestoreFixture.RestoreHook("Overwrite", $"if (echo planted > '{victim}') 2>/dev/null; then echo wrote; else echo refused; fi > '{result}'"));

        _ = await _fixture.CheckWithExitAsync(0, affected: false);

        Assert.Equal("refused", (await File.ReadAllTextAsync(result, Token)).Trim(), StringComparer.Ordinal);
        Assert.Equal("verified analyzer", await File.ReadAllTextAsync(victim, Token), StringComparer.Ordinal);
    }

    // #1369 S4-1b row 6, F1: a restore-time target that counts its runs (one line per run in the repository, `sandbox` when
    // $HOME is read-only) runs as often in a `check --full` that builds as in one with `--no-build`, and every run is inside
    // the sandbox: the build adds no restore of its own (`--no-restore`). Vacuity: on 3f0d7ebe1 every run was on the host
    // (`host` lines), and the build's implicit restore ran the target once more.
    [Fact]
    public async Task ACheckThatBuilds_RunsTheRestoreTimeCodeOnlyInTheSandboxedRestoreAsync()
    {
        string counter = Path.Combine(_fixture.ProjectDirectory, "restore-runs.txt");
        string probe = Path.Combine(_fixture.Home, "count.probe");
        await ArrangeAsync(TestRestoreFixture.RestoreHook("Count", $"if (: > '{probe}') 2>/dev/null; then echo host; else echo sandbox; fi >> '{counter}'"));

        _ = await _fixture.CheckWithExitAsync(0);
        string[] restoreOnly = await File.ReadAllLinesAsync(counter, Token);
        File.Delete(counter);
        (_, string buildOutput, string buildReport) = await _fixture.CheckAsync(affected: false, noBuild: false);
        string[] withBuild = File.Exists(counter) ? await File.ReadAllLinesAsync(counter, Token) : [];

        Assert.Contains("sy11a.buildSeconds", buildReport, StringComparison.Ordinal);
        Assert.NotEmpty(restoreOnly);
        Assert.Equal(restoreOnly, withBuild, StringComparer.Ordinal);
        Assert.All(withBuild, line => Assert.Equal("sandbox", line, StringComparer.Ordinal));
        Assert.False(File.Exists(probe), "restore-time code wrote the home" + Environment.NewLine + buildOutput);
    }

    // #1369 S4-1b: the decision is made once. The first PrepareAsync decides (no refusal, a bwrap, the network programs and the
    // run's packages folder `sy11a-test-packages-*`, owner-only under the resolved TMPDIR); the second gives the same answer
    // and the same packages with no second folder (PrepareAsync remembers its result); Dispose deletes the folder. Vacuity: on
    // 3f0d7ebe1 the type does not exist.
    [Fact]
    public async Task TheDecision_IsMadeOnce_AndItsPackagesFolderGoesWithItAsync()
    {
        await ArrangeAsync(body: string.Empty);
        TestSandboxDecision sandbox = new(_fixture.Repository);
        string runFolder;
        try
        {
            string? first = await sandbox.PrepareAsync(Token);
            ToolPackages packages = Assert.IsType<ToolPackages>(sandbox.Packages);
            string? second = await sandbox.PrepareAsync(Token);

            Assert.Null(first);
            Assert.Null(second);
            Assert.Same(packages, sandbox.Packages);
            Assert.NotNull(sandbox.BubblewrapPath);
            Assert.NotNull(sandbox.Network);
            runFolder = packages.RunFolder;
            Assert.Equal(TestSandboxDecision.Sandboxes, packages.Sandboxes, StringComparer.Ordinal);
            string folder = Assert.Single(TestRestoreFixture.GateFoldersIn(_fixture.Tmp));
            Assert.Equal(Path.GetFileName(runFolder), folder, StringComparer.Ordinal);
            Assert.StartsWith("sy11a-test-packages-", folder, StringComparison.Ordinal);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(runFolder));
        }
        finally
        {
            sandbox.Dispose();
        }

        Assert.Null(sandbox.Packages);
        Assert.False(Directory.Exists(runFolder));
        Assert.Empty(TestRestoreFixture.GateFoldersIn(_fixture.Tmp));
    }

    // #1369 S4-1b: the vacuity base tree's host restore (TestBuild.HostRestoreAsync, residual until S4-3) and the sandboxed
    // restore (TestRestore.RunAsync) start dotnet with the same arguments, ToolRestoreRun.Arguments's list for the target: a
    // stand-in dotnet records its arguments once on the host and once inside bwrap. Vacuity: on 3f0d7ebe1 HostRestoreAsync does
    // not exist (the class does not compile), and the host restore built its own list.
    [Fact]
    public async Task TheHostRestoreAndTheSandboxedRestore_StartDotnetWithTheSameArgumentsAsync()
    {
        await ArrangeAsync(body: string.Empty);
        string project = Path.Combine(_fixture.ProjectDirectory, "Lib.Tests.csproj");
        string hostRecord = Path.Combine(_fixture.Repository, "host-arguments.txt");
        string sandboxRecord = Path.Combine(_fixture.Repository, "sandbox-arguments.txt");
        using TestSandboxDecision sandbox = new(_fixture.Repository);

        BuildResult host = await TestBuild.HostRestoreAsync(project, _fixture.Repository, RecordingDotnet("host-bin", hostRecord), Token);
        TestRestoreOutcome? sandboxed = await TestRestore.RunAsync(project, _fixture.Repository, sandbox, RecordingDotnet("sandbox-bin", sandboxRecord), Token);

        Assert.True(host.ExitCode is 0, host.Output);
        Assert.True(sandboxed is null, sandboxed?.SandboxRefusal + sandboxed?.Failed?.Output);
        string[] hostArguments = await File.ReadAllLinesAsync(hostRecord, Token);
        Assert.Equal(hostArguments, await File.ReadAllLinesAsync(sandboxRecord, Token), StringComparer.Ordinal);
        Assert.Equal(ToolRestoreRun.Arguments(project, globalProperties: null), hostArguments.Take(5), StringComparer.Ordinal);
    }

    // A stand-in dotnet in the repository's `directory` that writes each argument on a line of `record` and exits 0.
    private string RecordingDotnet(string directory, string record)
        => InProcessRun.WriteExecutable(Path.Combine(_fixture.Repository, directory, "dotnet"), $"#!/bin/sh\nfor a in \"$@\"; do echo \"$a\"; done > '{record}'\n");

    // The fixture consuming the warm package from a repository whose only feed is empty, `otherBody` in its project file,
    // with the package warm in the host root (TestRestoreFixture.SeedHostRootAsync, as a host's own earlier restore would).
    private async Task ArrangeAWarmConsumerAsync(string otherBody)
    {
        string reference = TestRestoreFixture.PackageReference(WarmPackageId, WarmPackageVersion);
        await ArrangeAsync(reference + otherBody, "nuget.config", TestRestoreFixture.LocalFeedConfig, "feed/.keep", string.Empty);
        _ = await _fixture.SeedHostRootAsync(WarmPackageId, WarmPackageVersion, "lib/netstandard2.0/_._", string.Empty);
    }

    // Every path under `root`, relative and sorted.
    private static List<string> TreeOf(string root)
        => [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p)).Order(StringComparer.Ordinal)];
}
