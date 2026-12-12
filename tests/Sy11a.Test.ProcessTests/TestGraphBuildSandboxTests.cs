using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Arch.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// #1369 S4-2b: sy11a-test's project-graph read (TestGraphRead) and its build steps (TestBuild.BuildAsync) run in the gate's
/// tool load sandbox under the run's one decision (TestSandboxStep): the real <c>$HOME</c>, the host packages root, the tool's
/// own directory and the git state read-only, the repository and the step's own run directory writable, the run's temp root
/// bound by no sandbox (F4), no network, the PID namespace and --die-with-parent, with the restore's NuGet pair. Each step
/// writes into a folder of its run directory, and the host copies its regular files back (ToolRunOutput.CopyBack): a link or
/// a folder there is refused. Each row runs <c>check</c> or <c>mutate</c> in this process over the fixture of
/// <see cref="TestRestoreFixture"/> and skips on a host without a trusted, working bwrap, setpriv, unshare and pasta
/// (RestoreSandboxHost). Linux only (decision 0009). Rows 4 and 5 of the plan (the evidence plant, the process left behind)
/// are BuildSelectionRunProcessTests rows. Vacuity: on 9033bcc4f the graph read and the build ran on the host and read the
/// temp root directly: the marker, plant, hook, move, link, cold-SDK and preflight rows fail there; the warm-and-cold-package
/// row and the leftover-folder success/SY-BUILD arms pass there by design (guards).
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class TestGraphBuildSandboxTests : IDisposable
{
    private const string LargeTier = "  <PropertyGroup>\n    <Sy11aTestTier>large</Sy11aTestTier>\n  </PropertyGroup>\n";

    private const string BuildRefusalPrefix = "the build sandbox cannot run the build: ";

    private const string CopyRefusal = "wrote a link or a folder into its output: ";

    private readonly TestRestoreFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string RanMarker => Path.Combine(_fixture.ProjectDirectory, "hook.ran");

    // The run folders of the run's packages under the resolved TMPDIR (ToolPackages.ForRun, `sy11a-test-packages-*`).
    private string RunPackagesPrefix => Path.Combine(TestRestoreFixture.RealPathOf(_fixture.Tmp), "sy11a-test-packages-");

    // The fixture committed with `body` in its project file and `files` beside it, on a host that offers the sandbox.
    private async Task ArrangeAsync(string body, params string[] files)
    {
        await _fixture.CommitRepositoryAsync(body, files);
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_fixture.Repository);
    }

    // The markers of a step's code outside the repository: in $HOME, in the host packages root and in the running tool's own
    // directory (deleted on dispose), and the shell command that tries to write all three quietly.
    private (string[] Markers, string Command) OutsideMarkers(string name)
    {
        string[] markers = [Path.Combine(_fixture.Home, name + ".marker"), Path.Combine(_fixture.Home, ".nuget", "packages", name + ".marker"), _fixture.OutsideFile(AppContext.BaseDirectory)];
        return (markers, string.Concat(markers.Select(m => $"(echo planted > '{m}') 2>/dev/null; ")));
    }

    private static void AssertNoMarker(string[] markers, string output)
    {
        Assert.NotEmpty(markers);
        Assert.All(markers, marker => Assert.False(File.Exists(marker), "the step's code wrote " + marker + Environment.NewLine + output));
    }

    // A `check --full` that built, with no tool problem.
    private static void AssertBuiltClean(int exitCode, string output, string report)
    {
        Assert.True(exitCode is 0, output + report);
        Assert.Empty(TestRestoreFixture.ProblemsOf(report));
        Assert.Contains("sy11a.buildSeconds", report, StringComparison.Ordinal);
    }

    // A `check --full` that builds, over the fixture with a build hook `name` whose command - `command` of the hook's verdict
    // file `<project>/<name>.result` - writes its verdict there: the run and the verdict.
    private async Task<(int ExitCode, string Output, string Report, string Verdict)> CheckWithBuildHookAsync(string name, Func<string, string> command)
    {
        string verdict = Path.Combine(_fixture.ProjectDirectory, name + ".result");
        await ArrangeAsync(TestRestoreFixture.BuildHook(name, command(verdict)));
        (int exitCode, string output, string report) = await _fixture.CheckAsync(affected: false, noBuild: false);
        return (exitCode, output, report, (await File.ReadAllTextAsync(verdict, Token)).Trim());
    }

    // A `check --full` that builds, over the committed fixture, and passes with no tool problem.
    private async Task CheckBuildsCleanAsync()
    {
        (int exitCode, string output, string report) = await _fixture.CheckAsync(affected: false, noBuild: false);
        AssertBuiltClean(exitCode, output, report);
    }

    // A run that failed with exit 2 and the one tool problem `id`, whose message starts with `messageStart`: the message.
    private static string OneProblemOf(int exitCode, string output, string report, string id, string messageStart)
    {
        Assert.True(exitCode is 2, output + report);
        (string problemId, string message) = Assert.Single(TestRestoreFixture.ProblemsOf(report));
        Assert.Equal(id, problemId, StringComparer.Ordinal);
        Assert.StartsWith(messageStart, message, StringComparison.Ordinal);
        return message;
    }

    // A package's targets file with one target before `beforeTargets` that writes the folder it was imported from into
    // `<project>/<marker>`.
    private static string MarkerTargets(string name, string beforeTargets, string marker)
        => $"  <Target Name=\"{name}\" BeforeTargets=\"{beforeTargets}\">\n    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/{marker}\" Lines=\"$(MSBuildThisFileDirectory)\" Overwrite=\"true\" />\n  </Target>\n";

    // The one line `marker` in the fixture project holds.
    private async Task<string> MarkerLineAsync(string marker)
    {
        string path = Path.Combine(_fixture.ProjectDirectory, marker);
        Assert.True(File.Exists(path), marker + " was not written");
        return Assert.Single(await File.ReadAllLinesAsync(path, Token));
    }

    // #1369 S4-2b row 1: graph-read-time repository code (a target right before sy11a-test's listing target) writes a marker
    // into $HOME, the host packages root and the running tool's own directory, and one into its project to show it ran. After
    // `check --full`, `check --affected` and `mutate --full` (the project made large for mutate, so nothing is mutated) the code
    // ran and none of the three markers exists. Vacuity: on 9033bcc4f the graph read ran on the host and wrote all three.
    [Theory]
    [InlineData("check-full")]
    [InlineData("check-affected")]
    [InlineData("mutate-full")]
    public async Task GraphReadTimeCode_WritesNoMarkerIntoTheHomeTheHostRootOrTheToolDirectoryAsync(string command)
    {
        (string[] markers, string plant) = OutsideMarkers("graph");
        await ArrangeAsync(TestRestoreFixture.GraphHook("Plant", $"echo ran > '{RanMarker}'; {plant}true") + (command is "mutate-full" ? LargeTier : string.Empty));
        string output;
        if (command is "mutate-full")
        {
            (int exitCode, string[] lines) = await _fixture.MutateAsync(affected: false);
            output = "exit " + exitCode.ToString(CultureInfo.InvariantCulture) + ": " + string.Join(Environment.NewLine, lines);
        }
        else
        {
            bool affected = command is "check-affected";
            if (affected)
            {
                _fixture.ChangeASource();
            }

            output = await _fixture.CheckWithExitAsync(0, affected);
        }

        Assert.True(File.Exists(RanMarker), "the graph-read-time code did not run" + Environment.NewLine + output);
        AssertNoMarker(markers, output);
    }

    // #1369 S4-2b row 2, the F4 plant at graph time: graph-read-time code writes a test-facts file and a forged reference list
    // into the graph folder of the run's temp root (`sy11a-test-<32 hex>`, the folder the host reads the graph from) under
    // the run's TMPDIR. No sandbox binds the temp root (under /tmp the sandbox's tmpfs hides it, under $HOME the home is
    // read-only and the TMPDIR closed), and the copy-back resets the graph folder: `check --full` selects the solution's
    // project only, for a TMPDIR under /tmp and one under $HOME. Vacuity: on 9033bcc4f the read ran on the host, wrote into the
    // temp root's graph folder itself, and `Planted.Tests` was selected.
    [Theory]
    [InlineData("tmp")]
    [InlineData("home")]
    public async Task AGraphTimePlantIntoTheRunsGraphFolder_ChangesNeitherTheGraphNorTheSelectionAsync(string area)
    {
        string tmp = _fixture.UseTmpIn(area);
        string tempRoots = $"'{TestRestoreFixture.RealPathOf(tmp)}'/sy11a-test-{string.Concat(Enumerable.Repeat("[0-9a-f]", 32))}/";
        await ArrangeAsync(TestRestoreFixture.GraphHook("Plant", _fixture.GraphPlant(tempRoots)), TestRestoreFixture.PlantedProjectFile());

        string report = await _fixture.CheckWithExitAsync(0, affected: false);

        TestRestoreFixture.AssertThePlantIsNotSelected(report, tmp);
    }

    // #1369 S4-2b row 3: build-time repository code (a target before CoreCompile) writes the three outside markers and tries
    // to write the repository's `.git/hooks/pre-commit`. The build passes, the code ran, no marker exists, and the hook write
    // failed read-only (the git state is bound read-only). Vacuity: on 9033bcc4f the build ran on the host: the markers and the
    // hook were written.
    [Fact]
    public async Task BuildTimeCode_WritesNoMarker_AndItsGitHookWriteFailsReadOnlyAsync()
    {
        (string[] markers, string plant) = OutsideMarkers("build");
        string hook = Path.Combine(_fixture.Repository, ".git", "hooks", "pre-commit");
        string error = Path.Combine(_fixture.ProjectDirectory, "hook-write.error");

        (int exitCode, string output, string report, string verdict) = await CheckWithBuildHookAsync(
            "Plant", result => $"echo ran > '{RanMarker}'; {plant}if (echo planted > '{hook}') 2> '{error}'; then echo wrote; else echo refused; fi > '{result}'");

        AssertBuiltClean(exitCode, output, report);
        Assert.True(File.Exists(RanMarker), "the build-time code did not run" + Environment.NewLine + output);
        AssertNoMarker(markers, output);
        // The hook write was refused, read-only, and left no hook.
        string hookError = await File.ReadAllTextAsync(error, Token);
        Assert.Equal(("refused", true, false), (verdict, hookError.Contains("Read-only file system", StringComparison.Ordinal), File.Exists(hook)));
    }

    // #1369 S4-2b row 6, the pin of the run's packages folder: build-time code tries to move the run's packages folder
    // ($(NuGetPackageRoot), the run folder the sandboxed restore wrote) away and to plant a new folder at its spelling. Inside
    // the build sandbox the folder is a read-only bind, so the move fails, and the run passes; a move that did get through
    // would have to be caught by the pin (SandboxRootPin.RequireUnchanged after the step) as SYT-PREFLIGHT, exit 2. Never a
    // moved folder with a passing run. Vacuity: on 9033bcc4f the build ran on the host, the move went through and the run
    // passed.
    [Fact]
    public async Task ABuildThatMovesTheRunsPackagesFolder_IsRefusedInsideOrByThePinAsync()
    {
        (int exitCode, string output, string report, string moved) = await CheckWithBuildHookAsync(
            "Move", result => $"root='$(NuGetPackageRoot.TrimEnd(\"/\"))'; if mv \"$root\" \"$root.away\" 2>/dev/null; then mkdir \"$root\"; echo moved; else echo refused; fi > '{result}'");

        if (moved is "refused")
        {
            AssertBuiltClean(exitCode, output, report);
            return;
        }

        Assert.Equal("moved", moved, StringComparer.Ordinal);
        _ = OneProblemOf(exitCode, output, report, "SYT-PREFLIGHT", BuildRefusalPrefix);
    }

    // #1369 S4-2b row 7 (F3): a cold MSBuild SDK - a package of type MSBuildSdk on the repository's local feed, absent from the
    // host packages root - is fetched by the sandboxed restore into the run's packages folder, and the graph read and the build
    // find it there through the NuGet pair: both of its targets run, imported from the run folder, and the host root never
    // gets it. Vacuity: on 9033bcc4f the host read and build resolved the SDK themselves (the feed is a local folder), so the
    // build passes there too; the run-folder and host-root asserts are expected to fail there (the host read, with no NuGet
    // pair, fetched the SDK into the host root). The row guards against a sandboxed read or build without the pair.
    [Fact]
    public async Task AColdMsbuildSdk_IsFoundByTheGraphReadAndTheBuildThroughTheRunFolderAsync()
    {
        const string SdkId = "Sy11a.Test.Fixture.Sdk";
        string targets = "<Project>\n" + MarkerTargets("SdkGraph", TestGraphProtocol.ListReferencesTarget, "sdk-graph.ran") + MarkerTargets("SdkBuild", "CoreCompile", "sdk-build.ran") + "</Project>\n";
        await _fixture.PackAsync(Path.Combine(_fixture.Repository, "feed"), SdkId, "1.0.0", "MSBuildSdk", "Sdk/Sdk.props", "<Project />\n", "Sdk/Sdk.targets", targets);
        await ArrangeAsync($"  <Sdk Name=\"{SdkId}\" Version=\"1.0.0\" />\n", "nuget.config", TestRestoreFixture.LocalFeedConfig);

        await CheckBuildsCleanAsync();

        Assert.StartsWith(RunPackagesPrefix, await MarkerLineAsync("sdk-graph.ran"), StringComparison.Ordinal);
        Assert.StartsWith(RunPackagesPrefix, await MarkerLineAsync("sdk-build.ran"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_fixture.HostRoot, SdkId.ToLowerInvariant())), "the SDK reached the host packages root");
    }

    // #1369 S4-2b row 8: a warm package with build/*.targets comes from the host packages root (read-only) and a cold one from
    // the repository's feed through the run's packages folder; the sandboxed build imports both targets and passes. Vacuity:
    // passes on 9033bcc4f by design (as TestRestoreSandboxTests' warm-root row); it guards the two read-only binds of the build.
    [Fact]
    public async Task AWarmAndAColdPackageWithBuildTargets_BothRunInTheSandboxedBuildAsync()
    {
        const string WarmId = "Sy11a.Test.Fixture.WarmBuild";
        const string ColdId = "Sy11a.Test.Fixture.ColdBuild";
        string warm = await _fixture.SeedHostRootAsync(WarmId, "1.0.0", $"build/{WarmId}.targets", "<Project>\n" + MarkerTargets("WarmMark", "CoreCompile", "warm.ran") + "</Project>\n");
        await _fixture.PackAsync(Path.Combine(_fixture.Repository, "feed"), ColdId, "1.0.0", packageType: null, $"build/{ColdId}.targets", "<Project>\n" + MarkerTargets("ColdMark", "CoreCompile", "cold.ran") + "</Project>\n");
        await ArrangeAsync(warm + TestRestoreFixture.PackageReference(ColdId, "1.0.0"), "nuget.config", TestRestoreFixture.LocalFeedConfig);

        await CheckBuildsCleanAsync();

        Assert.StartsWith(_fixture.HostRoot + Path.DirectorySeparatorChar, await MarkerLineAsync("warm.ran"), StringComparison.Ordinal);
        Assert.StartsWith(RunPackagesPrefix, await MarkerLineAsync("cold.ran"), StringComparison.Ordinal);
    }

    // #1369 S4-2b row 9: graph-read-time code leaves links in the read's own output folder ($(Sy11aTestRunDir)): a test-facts
    // file and a reference list linked to forged ones that name a project outside the solution. The copy-back refuses the
    // links: SY-GRAPH (retried once, refused again), exit 2, and no fact of the forged files is read - the planted project is
    // nowhere in the report; the run leaves none of its folders. Vacuity: on 9033bcc4f the host parsed the folder itself,
    // followed both links, and selected `Planted.Tests` with exit 0.
    [Fact]
    public async Task ALinkInTheGraphOutput_IsSyGraph_AndItsTargetIsNeverReadAsync()
    {
        string forgedFacts = Path.Combine(_fixture.Repository, "forged.test.txt");
        string forgedReferences = Path.Combine(_fixture.Repository, "forged.ref.txt");
        string planted = _fixture.PlantedProject;
        string facts = $"project={planted}\nisTestProject=true\nisTestingPlatformApplication=\ntier=small\ntargetPath=/x/Planted.Tests.dll\ntargetFrameworks=\n";
        string[] files = [.. TestRestoreFixture.PlantedProjectFile(), "forged.test.txt", facts, "forged.ref.txt", planted + "\n"];
        await ArrangeAsync(TestRestoreFixture.GraphHook("Link", $"ln -sf '{forgedFacts}' '$(Sy11aTestRunDir)/x.test.txt'; ln -sf '{forgedReferences}' '$(Sy11aTestRunDir)/x.ref.txt'"), files);

        (int exitCode, string output, string report) = await _fixture.CheckAsync(affected: false);

        string message = OneProblemOf(exitCode, output, report, "SY-GRAPH", "the graph read " + CopyRefusal);
        // The refused entry is a link, the planted project reached no part of the report, and no run folder is left.
        Assert.Equal(
            (true, false, 0),
            (message.Contains(" is a symbolic link;", StringComparison.Ordinal), report.Contains("Planted.Tests", StringComparison.Ordinal), TestRestoreFixture.GateFoldersIn(_fixture.Tmp).Count));
    }

    // #1369 S4-2b row 10: no run directory of the graph read (`sy11a-test-graph-*`) or the build (`sy11a-test-build-*`), and
    // no other folder of the run, is left in the TMPDIR after a `check --full` that built and passed, one whose build failed
    // (SY-BUILD, a compile error), and one whose build step the sandbox refused (SYT-PREFLIGHT: the build-time code put a link
    // into its own step's output folder, which the copy-back refuses). Vacuity: the success and SY-BUILD arms pass on
    // 9033bcc4f (no such folders existed: a guard, paired with rows 1 and 3); the SYT-PREFLIGHT arm fails there (no step
    // folder, so no link, and the run passed).
    [Theory]
    [InlineData("passed")]
    [InlineData("SY-BUILD")]
    [InlineData("SYT-PREFLIGHT")]
    public async Task NoRunDirectoryOfTheGraphReadOrTheBuild_IsLeftInTmpAsync(string outcome)
    {
        string steps = $"'{TestRestoreFixture.RealPathOf(_fixture.Tmp)}'/sy11a-test-build-*/build";
        string body = outcome is "SYT-PREFLIGHT" ? TestRestoreFixture.BuildHook("Link", $"for d in {steps}; do ln -s /etc/passwd \"$d/evidence-999.json\"; done") : string.Empty;
        await ArrangeAsync(body);
        if (outcome is "SY-BUILD")
        {
            _fixture.Write("src/Lib.Tests/LibTests.cs", "#error the fixture does not compile\n");
        }

        (int exitCode, string output, string report) = await _fixture.CheckAsync(affected: false, noBuild: false);

        Assert.Empty(TestRestoreFixture.GateFoldersIn(_fixture.Tmp));
        if (outcome is "passed")
        {
            AssertBuiltClean(exitCode, output, report);
            return;
        }

        bool refused = outcome is "SYT-PREFLIGHT";
        _ = OneProblemOf(exitCode, output, report, outcome, refused ? BuildRefusalPrefix + "the build " + CopyRefusal : string.Empty);
        Assert.True(!refused || !report.Contains("sy11a.buildSeconds", StringComparison.Ordinal), "a refused build reported a build duration");
    }
}
