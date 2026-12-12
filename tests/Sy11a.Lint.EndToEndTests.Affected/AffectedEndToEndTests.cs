using System.Text.Json.Nodes;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The real <c>sy11a-lint check --affected</c> against one shared git repository (Lib, App -> Lib, Other), reset between tests.
/// The tests that assert on the plain edit in App share its run (<see cref="ScenarioRuns"/>).
/// </summary>
public sealed class AffectedEndToEndTests : IClassFixture<AffectedRepoFixture>, IAsyncLifetime
{
    private readonly AffectedRepoFixture _repo;

    public AffectedEndToEndTests(AffectedRepoFixture repo)
        => _repo = repo;

    public async ValueTask InitializeAsync() => await _repo.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task ResetAsync_RestoresBaselineEvenWhenOriginMasterWasMovedAsync()
    {
        _repo.Write("Moved.cs", "namespace Fixture;\n");
        _ = await Git.RunAsync(_repo.Root, "add", "-A");
        _ = await Git.RunAsync(_repo.Root, "commit", "-q", "-m", "moved");
        _ = await Git.RunAsync(_repo.Root, "update-ref", "refs/remotes/origin/master", "HEAD");

        await _repo.ResetAsync();

        Assert.Equal(_repo.BaselineSha, await Git.RunAsync(_repo.Root, "rev-parse", "refs/remotes/origin/master"));
        Assert.Equal(_repo.BaselineSha, await Git.RunAsync(_repo.Root, "rev-parse", "HEAD"));
        Assert.False(File.Exists(_repo.FullPath("Moved.cs")));
    }

    [Fact]
    public async Task EditInApp_SelectsOnlyAppAsync()
    {
        ToolRun run = await _repo.Runs.GetAsync(EditInApp, EditInAppScenario());

        run.AssertExit(0);
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        JsonNode[] selected = SelectedProjects(run);
        JsonNode app = Assert.Single(selected);
        Assert.Equal("App", (string?)app["project"]);
        Assert.Equal("changed", (string?)app["reason"]);
        Assert.Equal("App/App.csproj", (string?)app["path"]);
        Assert.Null(app["via"]);
        Assert.Equal("origin/master", (string?)Prop(run.Sarif, "sy11a.base")!["ref"]);
        Assert.Equal(["App/Runner.cs"], Prop(run.Sarif, "sy11a.changedFiles")!.AsArray().Select(n => (string?)n), StringComparer.Ordinal);
        AssertBuildSeconds(run);

        Assert.Contains("affected: 1 project(s) vs `origin/master` (", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("- `App` (changed)", run.Stdout, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^build: \d+\.\d s\r?$", run.Stdout);
    }

    [Fact]
    public async Task EditInLib_SelectsLibAndDependentAppAsync()
    {
        _repo.Append("Lib/Calculator.cs");

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(0);
        JsonNode[] selected = [.. SelectedProjects(run).OrderBy(p => (string?)p["project"], StringComparer.Ordinal)];
        Assert.Equal(["App", "Lib"], selected.Select(p => (string?)p["project"]), StringComparer.Ordinal);
        Assert.Equal("dependent", (string?)selected[0]["reason"]);
        Assert.Equal("Lib", (string?)selected[0]["via"]);
        Assert.Equal("changed", (string?)selected[1]["reason"]);

        AssertStdout(run, "Other", "- `Lib` (changed)", "- `App` (via `Lib`)");
    }

    [Fact]
    public async Task UntrackedFileInApp_CountsAsChangedAsync()
    {
        _repo.Write("App/Extra.cs", "namespace App;\n\npublic static class Extra\n{\n    public static int Value => 1;\n}\n");

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(0);
        Assert.Equal("App", (string?)Assert.Single(SelectedProjects(run))["project"]);
    }

    [Fact]
    public async Task FindingInUnselectedProject_IsNotReportedAsync()
    {
        ToolRun run = await _repo.Runs.GetAsync(EditInApp, EditInAppScenario());

        run.AssertExit(0);
        Assert.Empty(Results(run.Sarif));
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
    }

    [Fact]
    public async Task FindingInCompiledButUnselectedDependency_IsNotReportedAsync()
    {
        // A finding that does not stop the build (a lowered gated severity), so Lib compiles and App can build on it.
        _repo.Write("Lib/.editorconfig", "[*.cs]\ndotnet_diagnostic.CA1861.severity = none\n");
        _ = await Git.RunAsync(_repo.Root, "add", "-A");
        _ = await Git.RunAsync(_repo.Root, "commit", "-q", "-m", "lib finding");
        _ = await Git.RunAsync(_repo.Root, "update-ref", "refs/remotes/origin/master", "HEAD");
        _repo.Append("App/Runner.cs");

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(0);
        Assert.Empty(Results(run.Sarif));
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.Equal("App", (string?)Assert.Single(SelectedProjects(run))["project"]);
        // The SARIF files are named by a GUID now, so the project a log belongs to is read from what the report still carries:
        // exactly one source log, and the one project it can belong to is App; Lib never entered the run.
        _ = Assert.Single(Prop(run.Sarif, "sy11a.sourceLogs")!.AsArray());
        Assert.Equal("App/App.csproj", (string?)SelectedProjects(run)[0]["path"]);
        Assert.DoesNotContain(SelectedProjects(run), p => ((string?)p["path"])!.Contains("Lib", StringComparison.Ordinal));
        AssertStdout(run, "Lib", "- `App` (changed)");
    }

    [Fact]
    public async Task FindingInSelectedProject_IsReportedAsync()
    {
        _repo.Write("App/Widget.cs", "namespace App;\n\ninternal sealed class Widget\n{\n    internal int Count() => 42;\n}\n");

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(1);
        JsonNode result = Assert.Single(Results(run.Sarif), r => (string?)r["ruleId"] is "CA1822");
        Assert.Equal("App/Widget.cs", (string?)result["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]);
        Assert.Equal("findings", Property(run.Sarif, "sy11a.status"));
    }

    [Fact]
    public async Task DocsOnlyChange_IsNothingAffectedAndDoesNotBuildAsync()
    {
        _repo.Write("docs/readme.md", "# changed\n");

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(0);
        Assert.Equal("nothing-affected", Property(run.Sarif, "sy11a.status"));
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Empty(Prop(run.Sarif, "sy11a.sourceLogs")!.AsArray());
        Assert.Null(Prop(run.Sarif, "sy11a.buildSeconds"));
        Assert.Equal(["docs/readme.md"], Prop(run.Sarif, "sy11a.changedFiles")!.AsArray().Select(n => (string?)n), StringComparer.Ordinal);
        Assert.StartsWith("sy11a-lint: nothing affected", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("build:", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootBuildProps_SwitchesToFullAndNamesTheFileAsync()
    {
        _repo.ChangeRootBuildProps();

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        // Full means Other is checked too, so its CA1822 is reported.
        run.AssertExit(1);
        Assert.Equal("full", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal("Directory.Build.props", Property(run.Sarif, "sy11a.fullReason"));
        Assert.Contains(Results(run.Sarif), r => (string?)r["ruleId"] is "CA1822");
        Assert.Contains("full: `Directory.Build.props` changed", run.Stdout, StringComparison.Ordinal);
        AssertBuildSeconds(run);
    }

    [Fact]
    public async Task AffectedFallingBackToFull_StillRequiresEveryProjectToCompileAsync()
    {
        await File.WriteAllTextAsync(_repo.FullPath("Directory.Packages.props"), "<Project><!-- changed --></Project>", TestContext.Current.CancellationToken);
        _repo.Write(
            "Lib/Directory.Build.targets",
            """
            <Project>
              <Target Name="CoreCompile" />
            </Project>
            """);

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(2);
        Assert.Equal("full", Property(run.Sarif, "sy11a.mode"));
        Assert.Contains(
            Notifications(run.Sarif),
            n => (string?)n["descriptor"]!["id"] is "SY-NOTBUILT" && ((string?)n["message"]!["text"])!.StartsWith("Lib ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BaseOverride_IsUsedAndReportedAsync()
    {
        _ = await Git.RunAsync(_repo.Root, "symbolic-ref", "--delete", "refs/remotes/origin/HEAD");
        _repo.Append("App/Runner.cs");

        ToolRun run = await _repo.CheckAsync(["--affected", "--base", "origin/master"]);

        run.AssertExit(0);
        Assert.Equal("origin/master", (string?)Prop(run.Sarif, "sy11a.base")!["ref"]);
        Assert.Equal("App", (string?)Assert.Single(SelectedProjects(run))["project"]);
    }

    [Fact]
    public async Task NoOriginHead_ExitsTwoWithSyGitAsync()
    {
        _ = await Git.RunAsync(_repo.Root, "symbolic-ref", "--delete", "refs/remotes/origin/HEAD");
        _repo.Append("App/Runner.cs");

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(2);
        JsonNode problem = Assert.Single(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-GIT");
        Assert.Contains("--base", (string?)problem["message"]!["text"], StringComparison.Ordinal);
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
        Assert.Null(Prop(run.Sarif, "sy11a.buildSeconds"));
        Assert.Empty(Prop(run.Sarif, "sy11a.sourceLogs")!.AsArray());
        Assert.StartsWith("sy11a-lint: could not check", run.Stdout, StringComparison.Ordinal);
    }

    // #281: a project file is a valid --affected target, like --full. The build goes through a selection.slnx the tool writes.
    [Fact]
    public async Task ProjectTarget_WithChangeInIt_SelectsThatProjectAsync()
    {
        _repo.Append("App/Runner.cs");

        ToolRun run = await _repo.CheckAsync(["--affected"], _repo.FullPath("App/App.csproj"));

        run.AssertExit(0);
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        JsonNode app = Assert.Single(SelectedProjects(run));
        Assert.Equal("App", (string?)app["project"]);
        Assert.Equal("changed", (string?)app["reason"]);
        Assert.Equal("App/App.csproj", (string?)app["path"]);
        _ = Assert.Single(Prop(run.Sarif, "sy11a.sourceLogs")!.AsArray());
        AssertBuildSeconds(run);
        Assert.Contains("- `App` (changed)", run.Stdout, StringComparison.Ordinal);
    }

    // App references Lib only; Other is a project of the solution outside the closure, so a change in it counts nowhere.
    [Fact]
    public async Task ProjectTarget_WithChangeOutsideItsClosure_IsNothingAffectedAsync()
    {
        _repo.Append("Other/Widget.cs");

        ToolRun run = await _repo.CheckAsync(["--affected"], _repo.FullPath("App/App.csproj"));

        run.AssertExit(0);
        Assert.Equal("nothing-affected", Property(run.Sarif, "sy11a.status"));
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Empty(Results(run.Sarif));
        Assert.Empty(Notifications(run.Sarif));
        Assert.Empty(Prop(run.Sarif, "sy11a.sourceLogs")!.AsArray());
        Assert.Null(Prop(run.Sarif, "sy11a.buildSeconds"));
        Assert.DoesNotContain("Other", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Widget", run.Stdout, StringComparison.Ordinal);
        Assert.StartsWith("sy11a-lint: nothing affected", run.Stdout, StringComparison.Ordinal);
    }

    // `docs` holds no project or solution file, so the target resolves to nothing and the run stops with an affected-mode SY-GRAPH.
    [Fact]
    public async Task DirectoryTargetWithoutProjectFile_ExitsTwoWithSyGraphAsync()
    {
        ToolRun run = await _repo.CheckAsync(["--affected"], _repo.FullPath("docs"));

        run.AssertExit(2);
        JsonNode problem = Assert.Single(Notifications(run.Sarif));
        Assert.Equal("SY-GRAPH", (string?)problem["descriptor"]!["id"]);
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
    }

    [Fact]
    public async Task AffectedWithFull_ExitsTwoAsync()
    {
        ToolRun run = await RunAsync(["check", "--affected", "--full", _repo.Root]);

        run.AssertExit(2);
        Assert.Contains("cannot be combined", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BaseWithoutAffected_ExitsTwoAsync()
    {
        ToolRun run = await RunAsync(["check", "--base", "origin/master", _repo.Root]);

        run.AssertExit(2);
        Assert.Contains("--base needs --affected", run.Stderr, StringComparison.Ordinal);
    }

    // The references of the selected projects are built as dependencies, so they have build records: the layout set adds them
    // without a SY-NOTBUILT problem (it is raised only for a reference that did not compile).
    [Fact]
    public async Task EditInApp_ItsReferenceBuiltAsADependency_RaisesNoNotBuiltProblemAsync()
    {
        ToolRun run = await _repo.Runs.GetAsync(EditInApp, EditInAppScenario());

        run.AssertExit(0);
        Assert.Equal("App", (string?)Assert.Single(SelectedProjects(run))["project"]);
        AssertNoNotBuiltProblem(run);
        Assert.DoesNotContain("did not compile", run.Stdout, StringComparison.Ordinal);
        Assert.Empty(CheckRepo.SyRuleIds(run));
    }

    // The class's shared scenario (#864): one line appended to App/Runner.cs on the reset tree, then `check --affected`. The run
    // keeps its SARIF in memory, and each run writes its own SARIF file, so the later tests read nothing the reset changes.
    private const string EditInApp = "an appended line in App/Runner.cs";

    private Func<Task<ToolRun>> EditInAppScenario()
    {
        return async () =>
        {
            _repo.Append("App/Runner.cs");
            return await _repo.CheckAsync(["--affected"]);
        };
    }


    // The standard output lists the given lines and never names the absent project.
    private static void AssertStdout(ToolRun run, string absent, params string[] present)
    {
        Assert.All(present, line => Assert.Contains(line, run.Stdout, StringComparison.Ordinal));
        Assert.DoesNotContain(absent, run.Stdout, StringComparison.Ordinal);
    }

    private static JsonNode[] SelectedProjects(ToolRun run) => AffectedSarif.SelectedProjects(run);

    private static void AssertNoNotBuiltProblem(ToolRun run) => AffectedSarif.AssertNoNotBuiltProblem(run);

    private static void AssertBuildSeconds(ToolRun run)
    {
        JsonNode? seconds = Prop(run.Sarif, "sy11a.buildSeconds");
        Assert.True(seconds is not null, "sy11a.buildSeconds missing." + Environment.NewLine + run.Describe());
        Assert.True((double)seconds >= 0);
    }

    // #499: a *proj target is built through a selection.slnx the gate writes. Before the selection moved into the repository
    // that file sat in <TMPDIR>/sy11a-lint-<run>/slnf, so MSBuild's walk for Directory.Solution.props started in the OS
    // temp directory and imported whatever was planted there. TMPDIR points at a directory holding such a file (an Error
    // task plus a marker file). A planted NuGet.config is left out on purpose: the Error task already fails the build
    // on master, so a second planted file could not be told apart from it, and a solution-filter selection never reads it
    // (NuGet reads the config of each project's directory).
    [Fact]
    public async Task ProjectTarget_DoesNotImportDirectorySolutionPropsPlantedInTheTempDirectoryAsync()
    {
        string plantedDirectory = Directory.CreateDirectory(Path.Combine(E2eRoot.Path, "sy11a-lint-planted-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string plantedMarker = Path.Combine(plantedDirectory, "planted-marker.txt");
            await File.WriteAllTextAsync(
                Path.Combine(plantedDirectory, "Directory.Solution.props"),
                $"""
                <Project>
                  <Target Name="Sy11aPlanted" BeforeTargets="Restore;Build">
                    <WriteLinesToFile File="{plantedMarker}" Lines="planted" Overwrite="true" />
                    <Error Text="SY11A-PLANTED: the temp directory's Directory.Solution.props was imported" />
                  </Target>
                </Project>
                """,
                TestContext.Current.CancellationToken);
            // The repository's own Directory.Solution.targets: a full project build imports no Directory.Solution.*, so it stays silent.
            // obj/ is git-ignored in the fixture, so the marker does not count as a change to the tracked files.
            _repo.Write(
                "Directory.Solution.targets",
                """
                <Project>
                  <Target Name="Sy11aRepositoryMarker" BeforeTargets="Restore;Build">
                    <MakeDir Directories="$(MSBuildThisFileDirectory)obj" />
                    <WriteLinesToFile File="$(MSBuildThisFileDirectory)obj/sy11a-solution-marker.txt" Lines="repository" Overwrite="true" />
                  </Target>
                </Project>
                """);
            await _repo.CommitAsBaseAsync("solution marker");
            _ = Directory.CreateDirectory(_repo.FullPath("obj"));
            File.Delete(_repo.FullPath("obj/sy11a-solution-marker.txt"));
            _repo.Append("App/Runner.cs");

            ToolRun run = await _repo.CheckAsync(
                ["--affected"],
                _repo.FullPath("App/App.csproj"),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["TMPDIR"] = plantedDirectory });

            Assert.DoesNotContain("SY11A-PLANTED", run.Stdout + run.Stderr, StringComparison.Ordinal);
            Assert.False(File.Exists(plantedMarker), "the temp directory's Directory.Solution.props was imported." + Environment.NewLine + run.Describe());
            run.AssertExit(0);
            Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
            Assert.False(
                File.Exists(_repo.FullPath("obj/sy11a-solution-marker.txt")),
                "a *proj target imported the repository's Directory.Solution.targets." + Environment.NewLine + run.Describe());
        }
        finally
        {
            Directory.Delete(plantedDirectory, recursive: true);
        }
    }

    // #499: a solution target builds a selection.slnf whose parent solution is in the repository, so the repository's own
    // Directory.Solution.targets is imported in affected mode (as in a plain solution build) and a file planted in TMPDIR is not.
    [Fact]
    public async Task SolutionTarget_ImportsTheRepositorysDirectorySolutionTargets_NotTheTempDirectorysAsync()
    {
        string plantedDirectory = Directory.CreateDirectory(Path.Combine(E2eRoot.Path, "sy11a-lint-planted-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(plantedDirectory, "Directory.Solution.props"),
                """
                <Project>
                  <Target Name="Sy11aPlanted" BeforeTargets="Restore;Build">
                    <Error Text="SY11A-PLANTED: the temp directory's Directory.Solution.props was imported" />
                  </Target>
                </Project>
                """,
                TestContext.Current.CancellationToken);
            _repo.Write(
                "Directory.Solution.targets",
                """
                <Project>
                  <Target Name="Sy11aRepositoryMarker" BeforeTargets="Restore;Build">
                    <MakeDir Directories="$(MSBuildThisFileDirectory)obj" />
                    <WriteLinesToFile File="$(MSBuildThisFileDirectory)obj/sy11a-solution-marker.txt" Lines="repository" Overwrite="true" />
                  </Target>
                </Project>
                """);
            await _repo.CommitAsBaseAsync("solution marker");
            _ = Directory.CreateDirectory(_repo.FullPath("obj"));
            File.Delete(_repo.FullPath("obj/sy11a-solution-marker.txt"));
            _repo.Append("App/Runner.cs");

            ToolRun run = await _repo.CheckAsync(
                ["--affected"],
                _repo.FullPath("Affected.slnx"),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["TMPDIR"] = plantedDirectory });

            run.AssertExit(0);
            Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
            Assert.DoesNotContain("SY11A-PLANTED", run.Stdout + run.Stderr, StringComparison.Ordinal);
            Assert.True(
                File.Exists(_repo.FullPath("obj/sy11a-solution-marker.txt")),
                "the repository's own Directory.Solution.targets did not run in the affected build." + Environment.NewLine + run.Describe());
        }
        finally
        {
            Directory.Delete(plantedDirectory, recursive: true);
        }
    }

    // #499: a restore-time target that rewrites the selection. The restore of a solution filter never runs the per-project
    // Restore target, so the hook is _GenerateRestoreGraphProjectEntry, which does run for each project. The run directory is
    // bound read-only inside the sandbox (the repository itself stays writable), so the write fails with "Read-only file
    // system" and the restore fails: SY-BUILD, exit 2, and the selection is never swapped. The path is globbed
    // (artifacts/*/*/selection.*) because the gate flags the literal name of its own directory as a gate token.
    // The unsandboxed variant (SY-TRUST from the selection hash) cannot run here: the Linux sandbox has no
    // off switch and `sandbox: none (platform)` only exists elsewhere; BuildRequestSelectionTrustTests covers that check.
    [Fact]
    public async Task RestoreTargetRewritingTheSelection_FailsTheSandboxedRestore_AndLeavesNoRunDirectoryAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The read-only bind of the run directory is the Linux sandbox's.");
        _repo.Write(
            "Directory.Build.targets",
            """
            <Project>
              <Target Name="Sy11aRewriteSelection" BeforeTargets="_GenerateRestoreGraphProjectEntry">
                <ItemGroup>
                  <Sy11aSelection Include="$(MSBuildThisFileDirectory)artifacts/*/*/selection.*" />
                </ItemGroup>
                <WriteLinesToFile File="%(Sy11aSelection.FullPath)" Lines="&lt;Solution /&gt;" Overwrite="true" />
              </Target>
            </Project>
            """);
        await _repo.CommitAsBaseAsync("restore-time rewrite");
        _repo.Append("App/Runner.cs");

        ToolRun run = await _repo.CheckAsync(["--affected"]);

        run.AssertExit(2);
        Assert.Contains("sandbox: bwrap", run.Stdout, StringComparison.Ordinal);
        JsonNode problem = Assert.Single(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-BUILD");
        string message = problem["message"]!["text"]!.GetValue<string>();
        Assert.Contains("restore failed", message, StringComparison.Ordinal);
        Assert.Contains("Directory.Build.targets", message, StringComparison.Ordinal);
        Assert.Contains("selection.slnf", message, StringComparison.Ordinal);
        Assert.Contains("Read-only file system", message, StringComparison.Ordinal);
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-TRUST");
        string lintDirectory = _repo.FullPath("artifacts/sy11a-lint");
        Assert.Empty(Directory.GetDirectories(lintDirectory));
        Assert.Equal("*\n", await File.ReadAllTextAsync(Path.Combine(lintDirectory, ".gitignore"), TestContext.Current.CancellationToken));
    }
}
