using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The selection rows of the declared-read widening of `check --affected` (#1233, the miss of #1206): a test project that DECLARES it reads a changed
// repository file as text joins the selection, even when no ProjectReference connects it to the changed project. Every row fails on the base commit,
// where `DeclaredReadSelection` and the `.reads.txt` evidence do not exist (the project does not compile there; the incident row also fails by behaviour:
// `SelectAffectedTestProjects` returns today's selection without the project).
//
// The fixture is the incident: `src/Sy11a.Git/Cli/CliRoot.cs` changed; `Sy11a.Git.Tests` references the tool project (today's selection holds it) and
// `Sy11a.Cli.SmallTests` reads every tool's `CliRoot.cs` as text and has no ProjectReference to the tool.
public sealed class DeclaredReadSelectionTests : IDisposable
{
    private const string Root = "/repo";
    private const string ChangedRoot = "src/Sy11a.Git/Cli/CliRoot.cs";
    private const string CliSmall = "Sy11a.Cli.SmallTests";
    private const string GitTests = "Sy11a.Git.Tests";
    private const string CatalogSmall = "Sy11a.Catalog.SmallTests";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Tests(string name) => $"{Root}/tests/{name}/{name}.csproj";

    private static TestProjectFacts Facts(string name, string tier = "small", string? projectPath = null)
    {
        return new(
            ProjectPath: projectPath ?? Tests(name),
            IsTestProject: "true",
            IsTestingPlatformApplication: string.Empty,
            Tier: tier,
            TargetPath: $"{Root}/tests/{name}/bin/{name}.dll",
            TargetFrameworks: string.Empty,
            LangVersion: string.Empty,
            TargetFramework: string.Empty);
    }

    private static AffectedTestSelection TodaysSelectionOf(params string[] names)
    {
        List<TestProject> all = TestProjectSelector.Select([.. names.Select(name => Facts(name))], allowedProjectPaths: null, Root, []);
        IReadOnlyList<RunProject> runProjects =
            [.. all.Select(project => new RunProject(project.Name, project.RepoRelativePath, "dependent", Via: "Sy11a.Git"))];
        return new AffectedTestSelection(all, runProjects, FullReason: null, [.. all.Select(project => project.ProjectPath)]);
    }

    // A `.reads.txt`: line 1 the project, then the absolute path of every declared read.
    private void WriteReads(string name, params string[] reads)
    {
        _ = _temp.WriteFile(
            name + ".reads.txt",
            string.Concat(reads.Prepend(Tests(name)).Select(line => line + "\n")));
    }

    private static string Abs(string repositoryRelative) => $"{Root}/{repositoryRelative}";

    private static string[] Names(AffectedTestSelection selection)
    {
        string[] names = [.. selection.TestProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        string[] runNames = [.. selection.SelectedRunProjects.Select(project => project.Name).Order(StringComparer.Ordinal)];
        Assert.Equal(names, runNames);
        return names;
    }

    private AffectedTestSelection Apply(
        AffectedTestSelection today,
        IReadOnlyList<TestProjectFacts> facts,
        IReadOnlyList<string>? changed,
        List<ToolProblem>? problems = null)
        => DeclaredReadSelection.Apply(today, facts, changed, _temp.Path, Root, problems ?? []);

    private static IReadOnlyList<TestProjectFacts> IncidentFacts() => [Facts(CliSmall), Facts(GitTests)];

    private void WriteIncidentReads()
    {
        WriteReads(CliSmall, Abs(ChangedRoot), Abs("src/Sy11a.Lint/Cli/CliRoot.cs"));
        WriteReads(GitTests);
    }

    // The incident: the changed file is read by a project the ProjectReference graph does not reach; it joins the run with its own reason, and the
    // build follows the selection.
    [Fact]
    public void ADeclaredReadOfAChangedFile_AddsTheDeclaringProjectWithItsOwnReason()
    {
        WriteIncidentReads();
        AffectedTestSelection today = TodaysSelectionOf(GitTests);

        AffectedTestSelection widened = Apply(today, IncidentFacts(), [ChangedRoot]);

        Assert.Equal([CliSmall, GitTests], Names(widened));
        RunProject added = Assert.Single(widened.SelectedRunProjects, project => project.Name is CliSmall);
        Assert.Equal("declared read", added.Reason);
        Assert.Null(added.Via);
        Assert.Equal("tests/Sy11a.Cli.SmallTests/Sy11a.Cli.SmallTests.csproj", added.Path);
        Assert.Equal("dependent", Assert.Single(widened.SelectedRunProjects, project => project.Name is GitTests).Reason);
        Assert.NotNull(widened.PerProjectBuildTargets);
        string[] expectedTargets = [Tests(GitTests), Tests(CliSmall)];
        Assert.Equal(expectedTargets, widened.PerProjectBuildTargets, StringComparer.Ordinal);
    }

    // The widening goes through the selection entry point (`CommonSteps.SelectAffectedTestProjects`), the way `check` calls it.
    [Fact]
    public void TheSelectionEntryPoint_AddsTheDeclaringProject()
    {
        WriteIncidentReads();
        AffectedSelection selection = new(
            AffectedKind.Projects,
            [new SelectedProject(GitTests, Tests(GitTests), SelectionReason.Dependent, "Sy11a.Git")],
            FullReason: null);

        AffectedTestSelection selected = CommonSteps.SelectAffectedTestProjects(
            IncidentFacts(), selection, Root, [], [ChangedRoot], graph: null, _temp.Path);

        Assert.Equal([CliSmall, GitTests], Names(selected));
    }

    // A project today's selection already holds keeps its own reason; it is not added twice.
    [Fact]
    public void ADeclaringProjectTheSelectionAlreadyHolds_KeepsItsReasonAndIsNotAddedTwice()
    {
        WriteIncidentReads();
        AffectedTestSelection today = TodaysSelectionOf(CliSmall, GitTests);

        AffectedTestSelection widened = Apply(today, IncidentFacts(), [ChangedRoot]);

        Assert.Same(today, widened);
        Assert.Equal([CliSmall, GitTests], Names(widened));
        Assert.All(widened.SelectedRunProjects, project => Assert.Equal("dependent", project.Reason));
    }

    // A change no declaration names adds nothing: the very selection comes back.
    [Fact]
    public void AnUnrelatedChange_AddsNothing()
    {
        WriteIncidentReads();
        AffectedTestSelection today = TodaysSelectionOf(GitTests);

        Assert.Same(today, Apply(today, IncidentFacts(), ["src/Sy11a.Git/Cli/Other.cs"]));
    }

    // The widening keeps what the narrowings of today's selection set: the policy-only note, the full reason, the build targets.
    [Fact]
    public void TheWidening_KeepsThePolicyOnlyNoteAndTheFullReason()
    {
        WriteIncidentReads();
        AffectedTestSelection today = TodaysSelectionOf(GitTests) with { PolicyOnlyNote = "policy line" };

        AffectedTestSelection widened = Apply(today, IncidentFacts(), [ChangedRoot]);

        Assert.Equal("policy line", widened.PolicyOnlyNote);
        Assert.Null(widened.FullReason);
        Assert.Equal([CliSmall, GitTests], Names(widened));
    }

    // A full selection already holds every test project: nothing to add.
    [Fact]
    public void AFullSelection_IsUnchanged()
    {
        WriteIncidentReads();
        AffectedSelection full = new(AffectedKind.Full, [], "Directory.Build.props");

        AffectedTestSelection selected = CommonSteps.SelectAffectedTestProjects(
            IncidentFacts(), full, Root, [], [ChangedRoot, "Directory.Build.props"], graph: null, _temp.Path);

        Assert.Equal([CliSmall, GitTests], Names(selected));
        Assert.All(selected.SelectedRunProjects, project => Assert.NotEqual("declared read", project.Reason, StringComparer.Ordinal));
    }

    // The callers without evidence keep today's selection: no change set (mutate), no graph run dir, an empty change set.
    [Fact]
    public void WithoutAChangeSetOrARunDirectory_TodaysSelectionStays()
    {
        WriteIncidentReads();
        AffectedTestSelection today = TodaysSelectionOf(GitTests);

        Assert.Same(today, Apply(today, IncidentFacts(), changed: null));
        Assert.Same(today, Apply(today, IncidentFacts(), changed: []));
        Assert.Same(today, DeclaredReadSelection.Apply(today, IncidentFacts(), [ChangedRoot], graphDirectory: null, Root, []));
    }

    // A run dir that does not exist holds no evidence for any project: the facts' projects are unknown, not skipped (a missing directory never skips a
    // test), so the selection grows by every project it did not hold - unless there are none.
    [Fact]
    public void AMissingRunDirectory_HoldsNoEvidenceAndSkipsNoProject()
    {
        string missing = _temp.Combine("nowhere");
        AffectedTestSelection today = TodaysSelectionOf(GitTests);

        Assert.Same(today, DeclaredReadSelection.Apply(today, [Facts(GitTests)], [ChangedRoot], missing, Root, []));
        AffectedTestSelection widened = DeclaredReadSelection.Apply(today, IncidentFacts(), [ChangedRoot], missing, Root, []);

        Assert.Equal("declared reads unknown (no .reads.txt)", Assert.Single(widened.SelectedRunProjects, project => project.Name is CliSmall).Reason);
    }

    // A project the facts name and no `.reads.txt` names has unknown reads: it runs, and the reason says the evidence is missing.
    [Fact]
    public void AProjectWithoutReadsEvidence_IsAddedWithTheMissingEvidenceReason()
    {
        WriteReads(GitTests);
        AffectedTestSelection today = TodaysSelectionOf(GitTests);

        AffectedTestSelection widened = Apply(today, IncidentFacts(), ["README.md"]);

        Assert.Equal([CliSmall, GitTests], Names(widened));
        Assert.Equal("declared reads unknown (no .reads.txt)", Assert.Single(widened.SelectedRunProjects, project => project.Name is CliSmall).Reason);
        Assert.Contains(Tests(CliSmall), widened.PerProjectBuildTargets!, StringComparer.Ordinal);
    }

    // The declaring project's facts are unusable (a tier that is none of small/medium/large): the run fails closed with one problem, the project is not
    // added, and a problem already reported is not reported twice.
    [Fact]
    public void ADeclaringProjectWithABadTier_IsOneProblemAndNotAdded()
    {
        WriteIncidentReads();
        TestProjectFacts[] facts = [Facts(CliSmall, tier: "bogus"), Facts(GitTests)];
        AffectedTestSelection today = TodaysSelectionOf(GitTests);
        List<ToolProblem> problems = [];

        AffectedTestSelection widened = Apply(today, facts, [ChangedRoot], problems);

        Assert.Same(today, widened);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-PROJECT", problem.Id);
        Assert.Contains(CliSmall, problem.Message, StringComparison.Ordinal);

        _ = Apply(today, facts, [ChangedRoot], problems);

        _ = Assert.Single(problems);
    }

    // The question the Nothing-affected exit asks: does any project declare a read of a changed file.
    [Fact]
    public void DeclaresAnyOf_IsTrueOnlyForAChangedFileSomeProjectDeclares()
    {
        WriteIncidentReads();

        Assert.True(DeclaredReadSelection.DeclaresAnyOf([ChangedRoot], _temp.Path, Root));
        Assert.True(DeclaredReadSelection.DeclaresAnyOf(["README.md", ChangedRoot], _temp.Path, Root));
        Assert.False(DeclaredReadSelection.DeclaresAnyOf(["README.md"], _temp.Path, Root));
        Assert.False(DeclaredReadSelection.DeclaresAnyOf([], _temp.Path, Root));
        Assert.False(DeclaredReadSelection.DeclaresAnyOf([ChangedRoot], graphDirectory: null, Root));
        Assert.False(DeclaredReadSelection.DeclaresAnyOf([ChangedRoot], _temp.Combine("nowhere"), Root));
    }

    // The Nothing path (fix1): a change set of files no project owns (`catalog/rules.json`) selects nothing through the graph, and the project that
    // declares the read still runs.
    [Fact]
    public void ANothingSelectionWithADeclaredRead_RunsTheDeclaringProject()
    {
        WriteReads(CatalogSmall, Abs("catalog/rules.json"));
        WriteReads(CliSmall, Abs(ChangedRoot));
        AffectedSelection nothing = new(AffectedKind.Nothing, [], FullReason: null);

        AffectedTestSelection selected = CommonSteps.SelectAffectedTestProjects(
            [Facts(CatalogSmall), Facts(CliSmall)], nothing, Root, [], ["catalog/rules.json"], graph: null, _temp.Path);

        Assert.Equal([CatalogSmall], Names(selected));
        Assert.Equal("declared read", Assert.Single(selected.SelectedRunProjects).Reason);
        Assert.True(DeclaredReadSelection.DeclaresAnyOf(["catalog/rules.json"], _temp.Path, Root));
    }

    // A file the change DELETED matches the glob a project declares (MSBuild expanded the glob at evaluation, so the deleted file is not among the
    // items): the pattern survives in the project file's own Include.
    [Fact]
    public void ADeletedFileUnderADeclaredGlob_SelectsTheDeclaringProject()
    {
        string project = _temp.Combine("tests", CliSmall, CliSmall + ".csproj");
        _ = _temp.WriteFile(
            Path.Combine("tests", CliSmall, CliSmall + ".csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <Sy11aTestRepositoryReads Include=\"../../src/*/Cli/CliRoot.cs\" />\n  </ItemGroup>\n</Project>\n");
        string root = _temp.Path;
        TestProjectFacts fact = Facts(CliSmall, projectPath: project);
        _ = _temp.WriteFile(
            "run/" + CliSmall + ".reads.txt",
            project + "\n" + Path.Combine(root, "src", "Sy11a.Lint", "Cli", "CliRoot.cs") + "\n");
        AffectedTestSelection today = new([], [], FullReason: null, []);

        AffectedTestSelection widened = DeclaredReadSelection.Apply(today, [fact], ["src/Sy11a.Git/Cli/CliRoot.cs"], _temp.Combine("run"), root, []);

        Assert.Equal([CliSmall], Names(widened));
        Assert.Equal("declared read", Assert.Single(widened.SelectedRunProjects).Reason);
        Assert.Same(today, DeclaredReadSelection.Apply(today, [fact], ["src/Sy11a.Git/Cli/Deeper/CliRoot.cs"], _temp.Combine("run"), root, []));
    }

    // The pattern the project declares in the `Sy11aTestRepositoryReadPatterns` property travels in the `.reads.txt` as a line of its own, glob
    // unexpanded: the line covers a changed file that no item names (the project file is not needed to read it).
    [Fact]
    public void AGlobLineInTheReadsFile_CoversAChangedFileNoItemNames()
    {
        WriteReads(CliSmall, $"{Root}/tests/{CliSmall}/../../src/*/Cli/CliRoot.cs");
        WriteReads(GitTests);
        AffectedTestSelection today = TodaysSelectionOf(GitTests);

        AffectedTestSelection widened = Apply(today, IncidentFacts(), ["src/Gone/Cli/CliRoot.cs"]);

        Assert.Equal([CliSmall, GitTests], Names(widened));
        Assert.Same(today, Apply(today, IncidentFacts(), ["src/Gone/Cli/Deeper/CliRoot.cs"]));
    }

    // A glob line of the same segment count whose segments do not match the changed file's selects nothing: the very selection comes back.
    [Fact]
    public void AGlobLineWhoseSegmentsDoNotMatchTheChangedFile_AddsNothing()
    {
        WriteReads(CliSmall, $"{Root}/tests/{CliSmall}/../../src/*/Cli/CliRoot.cs");
        WriteReads(GitTests);
        AffectedTestSelection today = TodaysSelectionOf(GitTests);

        Assert.Same(today, Apply(today, IncidentFacts(), ["src/Gone/Cli/Other.cs"]));
        Assert.Same(today, Apply(today, IncidentFacts(), ["lib/Gone/Cli/CliRoot.cs"]));
    }
}
