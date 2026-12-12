using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// SY-LAYOUT on the paths of the real <c>sy11a-lint check --affected</c>: the selected projects, the direct references of the
/// selection, and the full fallback. Its own repository (Lib, App -> Lib, Other), reset between tests; split from
/// <see cref="AffectedEndToEndTests"/> (#864) so that the two classes run in parallel.
/// </summary>
public sealed class AffectedLayoutEndToEndTests(AffectedRepoFixture repo) : IClassFixture<AffectedRepoFixture>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await repo.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static readonly string[] _buildOutputDirectories = ["bin", "obj"];

    private const string ReferenceToLib = "<ProjectReference Include=\"../Lib/Lib.csproj\" />";
    private const string TestOutsideApp = "App is a test project outside tests/; move it under tests/";

    // The selected-projects path: App turned into a test project in place (a tier in src-level App/) is changed, selected
    // alone, and reported at its project file.
    [Fact]
    public async Task TestProjectOutsideTestsInTheSelection_IsALayoutFindingAsync()
    {
        MakeAppATestProject("App/App.csproj");

        ToolRun run = await repo.CheckAsync(["--affected"]);

        run.AssertExit(1);
        AssertAppSelectedAlone(run);
        AssertOnlyLayoutFinding(run, "App/App.csproj", TestOutsideApp);
    }

    // The selected-projects path reads the dependents from the graph: with App (a test project) and Lib both moved under
    // tests/, Lib is a library only test projects reference and is clean; Lib on its own under tests/, still referenced by
    // App in place, is not.
    [Fact]
    public async Task SupportLibraryUnderTestsInTheSelection_IsCleanOnlyWhileTestsAloneReferenceItAsync()
    {
        try
        {
            MoveUnderTests("Lib", "App");
            MakeAppATestProject("tests/App/App.csproj");
            ToolRun clean = await CheckAnEditOfTheMovedLibAsync("App and Lib under tests/");

            clean.AssertExit(0);
            AssertLibAndAppSelected(clean);
            Assert.Empty(CheckRepo.SyRuleIds(clean));
        }
        finally
        {
            DeleteTestsDirectory();
        }
    }

    [Fact]
    public async Task ProductionLibraryUnderTestsReferencedFromOutside_IsALayoutFindingInTheSelectionAsync()
    {
        try
        {
            MoveUnderTests("Lib");
            string app = repo.FullPath("App/App.csproj");
            await File.WriteAllTextAsync(
                app,
                (await File.ReadAllTextAsync(app, TestContext.Current.CancellationToken)).Replace("../Lib/Lib.csproj", "../tests/Lib/Lib.csproj", StringComparison.Ordinal),
                TestContext.Current.CancellationToken);
            ToolRun run = await CheckAnEditOfTheMovedLibAsync("Lib under tests/");

            run.AssertExit(1);
            AssertLibAndAppSelected(run);
            Assert.Equal(["SY-LAYOUT"], CheckRepo.SyRuleIds(run));
            CheckRepo.AssertSingleAt(
                run,
                "SY-LAYOUT",
                "tests/Lib/Lib.csproj",
                1,
                "Lib is a production project under tests/; move it out of tests/ (only a library referenced by test projects alone may live there)");
        }
        finally
        {
            DeleteTestsDirectory();
        }
    }

    // SY-LAYOUT also judges the direct references of the selection: Lib sits under tests/ and nothing selected touched it, but
    // App (in place) gains a reference to it in this change, so it is a production library under tests/ referenced from outside.
    [Fact]
    public async Task ProductionLibraryUnderTestsGainingAReferenceFromOutside_IsALayoutFindingOfTheUnselectedReferenceAsync()
    {
        ToolRun run = await CheckAfterAppGainsAReferenceAsync(["Lib"], "App/App.csproj", "../tests/Lib/Lib.csproj", appIsTest: false);

        run.AssertExit(1);
        AssertAppSelectedAlone(run);
        AssertOnlyLayoutFinding(
            run,
            "tests/Lib/Lib.csproj",
            "Lib is a production project under tests/; move it out of tests/ (only a library referenced by test projects alone may live there)");
        AffectedSarif.AssertNoNotBuiltProblem(run);
    }

    // The same reference from a test project is the allowed shape: a library under tests/ that tests/ alone reference is clean.
    [Fact]
    public async Task TestProjectGainingAReferenceToASupportLibraryUnderTests_IsCleanAsync()
    {
        ToolRun run = await CheckAfterAppGainsAReferenceAsync(["App", "Lib"], "tests/App/App.csproj", "../Lib/Lib.csproj", appIsTest: true);

        run.AssertExit(0);
        AssertAppSelectedAlone(run);
        Assert.Empty(CheckRepo.SyRuleIds(run));
        AffectedSarif.AssertNoNotBuiltProblem(run);
    }

    // The base has the named projects under tests/ and App without a reference to Lib; the change gives App the reference.
    private async Task<ToolRun> CheckAfterAppGainsAReferenceAsync(string[] moved, string appProject, string reference, bool appIsTest)
    {
        try
        {
            MoveUnderTests(moved);
            if (appIsTest)
            {
                MakeAppATestProject(appProject);
            }

            ReplaceInFile(appProject, ReferenceToLib, string.Empty);
            await repo.CommitAsBaseAsync("projects under tests/, App without a reference");
            ReplaceInFile(appProject, "<ItemGroup>", $"<ItemGroup>\n    <ProjectReference Include=\"{reference}\" />");

            return await repo.CheckAsync(["--affected"]);
        }
        finally
        {
            DeleteTestsDirectory();
        }
    }

    private static void AssertAppSelectedAlone(ToolRun run)
    {
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal("App", (string?)Assert.Single(AffectedSarif.SelectedProjects(run))["project"]);
    }

    private static void AssertOnlyLayoutFinding(ToolRun run, string projectFile, string message)
    {
        Assert.Equal(["SY-LAYOUT"], CheckRepo.SyRuleIds(run));
        CheckRepo.AssertSingleAt(run, "SY-LAYOUT", projectFile, 1, message);
    }

    // The full fallback of --affected (a root build file changed) checks every project, and SY-LAYOUT with it.
    [Fact]
    public async Task AffectedFallingBackToFull_StillReportsTheLayoutAsync()
    {
        repo.ChangeRootBuildProps();
        MakeAppATestProject("App/App.csproj");

        ToolRun run = await repo.CheckAsync(["--affected"]);

        run.AssertExit(1);
        Assert.Equal("full", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal(["SY-LAYOUT"], CheckRepo.SyRuleIds(run));
        CheckRepo.AssertSingleAt(run, "SY-LAYOUT", "App/App.csproj", 1, TestOutsideApp);
    }

    // Commits the arrangement as the base, then appends a line to the moved tests/Lib/Calculator.cs and checks the change.
    private async Task<ToolRun> CheckAnEditOfTheMovedLibAsync(string baseMessage)
    {
        await repo.CommitAsBaseAsync(baseMessage);
        repo.Append("tests/Lib/Calculator.cs");
        return await repo.CheckAsync(["--affected"]);
    }

    // An edit in Lib selects Lib and its dependent App, in affected mode.
    private static void AssertLibAndAppSelected(ToolRun run)
    {
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Equal(["App", "Lib"], AffectedSarif.SelectedProjects(run).Select(p => (string?)p["project"]).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private void ReplaceInFile(string relativePath, string from, string to)
    {
        string full = repo.FullPath(relativePath);
        File.WriteAllText(full, File.ReadAllText(full).Replace(from, to, StringComparison.Ordinal));
    }

    private void MakeAppATestProject(string relativePath)
    {
        string full = repo.FullPath(relativePath);
        File.WriteAllText(full, File.ReadAllText(full).Replace("</Project>", "  <PropertyGroup>\n    <Sy11aTestTier>small</Sy11aTestTier>\n  </PropertyGroup>\n\n</Project>", StringComparison.Ordinal));
    }

    // Moves the named project directories (without their ignored bin/ and obj/) under tests/ and points the solution there.
    private void MoveUnderTests(params string[] projects)
    {
        string solution = repo.FullPath("Affected.slnx");
        string text = File.ReadAllText(solution);
        foreach (string project in projects)
        {
            string from = repo.FullPath(project);
            foreach (string output in _buildOutputDirectories.Select(d => Path.Combine(from, d)).Where(d => Directory.Exists(d)))
            {
                Directory.Delete(output, recursive: true);
            }

            _ = Directory.CreateDirectory(repo.FullPath("tests"));
            Directory.Move(from, repo.FullPath(Path.Combine("tests", project)));
            text = text.Replace($"Path=\"{project}/", $"Path=\"tests/{project}/", StringComparison.Ordinal);
        }

        File.WriteAllText(solution, text);
    }

    // The reset restores the moved projects from git but keeps ignored build output, so the tests/ directory goes by hand.
    private void DeleteTestsDirectory()
    {
        string tests = repo.FullPath("tests");
        if (!Directory.Exists(tests))
        {
            return;
        }

        Directory.Delete(tests, recursive: true);
    }
}
