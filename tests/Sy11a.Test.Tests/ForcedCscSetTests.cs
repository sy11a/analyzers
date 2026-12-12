using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The forced-Csc set of an affected run (#1184): which projects the evidence round compiles again, the fail-closed
// check for a forced project without a record, and the arguments of the three kinds of build step.
public sealed class ForcedCscSetTests : IDisposable
{
    private const string PlainProject = "<Project Sdk=\"Microsoft.NET.Sdk\" />";

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private string Production(string name, string projectText = PlainProject)
        => _repo.WriteFile($"src/{name}/{name}.csproj", projectText);

    private TestProject TestProjectOf(string name, string tier)
    {
        string project = _repo.WriteFile($"tests/{name}/{name}.csproj", PlainProject);
        return new TestProject(name, project, $"tests/{name}/{name}.csproj", Path.Combine(_repo.Path, "tests", name, "bin", $"{name}.dll"), new TestTierLimit(tier, 1, "1m"));
    }

    private static AffectedRunInputs Inputs(string[] changedFiles, string[] headProjects, string[] production, string[] built)
    {
        ChangedLines changed = new(changedFiles.ToDictionary(static p => p, static _ => new ChangedFileLines(WholeFile: true, []), StringComparer.Ordinal), NoRepositoryRoot.Value);
        TestChangeAnalysis changes = new([], new HashSet<string>(StringComparer.Ordinal), changed, headProjects);
        return new AffectedRunInputs(
            changes, [], new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(production, StringComparer.Ordinal), new HashSet<string>(built, StringComparer.Ordinal));
    }

    [Fact]
    public void A_built_production_project_that_owns_a_changed_cs_file_is_forced_and_an_unrelated_one_is_not()
    {
        string changed = Production("Changed");
        string unrelated = Production("Unrelated");

        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs(["src/Changed/Code.cs"], ["src/Changed/Changed.csproj", "src/Unrelated/Unrelated.csproj"], [changed, unrelated], [changed, unrelated]),
            [], _repo.Path);

        Assert.Equal([changed], set.Projects);
    }

    [Fact]
    public void A_changed_file_that_is_not_a_cs_file_forces_nothing()
    {
        string project = Production("Data");

        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs(["src/Data/readme.md"], ["src/Data/Data.csproj"], [project], [project]), [], _repo.Path);

        Assert.Empty(set.Projects);
    }

    [Fact]
    public void A_changed_production_project_that_is_not_built_in_this_run_is_not_forced()
    {
        string notBuilt = Production("NotBuilt");

        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs(["src/NotBuilt/Code.cs"], ["src/NotBuilt/NotBuilt.csproj"], [notBuilt], []), [], _repo.Path);

        Assert.Empty(set.Projects);
    }

    [Fact]
    public void A_changed_file_under_a_nested_project_forces_the_nested_project_and_not_its_parent()
    {
        string parent = Production("Parent");
        string child = _repo.WriteFile("src/Parent/Child/Child.csproj", PlainProject);

        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs(["src/Parent/Child/Code.cs"], ["src/Parent/Parent.csproj", "src/Parent/Child/Child.csproj"], [parent, child], [parent, child]),
            [], _repo.Path);

        Assert.Equal([child], set.Projects);
    }

    [Theory]
    [InlineData("medium", true)]
    [InlineData("large", true)]
    [InlineData("small", false)]
    public void A_running_test_project_is_forced_for_the_small_candidates_report_only_in_a_medium_or_large_tier(string tier, bool forced)
    {
        TestProject project = TestProjectOf("Some.Tests", tier);

        ForcedCscSet set = ForcedCscSet.Compute(Inputs([], [], [], []), [project], _repo.Path);

        string[] expected = forced ? [project.ProjectPath] : [];
        Assert.Equal(expected, set.Projects);
    }

    [Fact]
    public void A_production_project_linking_a_source_from_another_directory_is_forced_without_a_changed_file()
    {
        string linking = Production("Linking", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Compile Include=\"../Shared/X.cs\" /></ItemGroup></Project>");
        string plain = Production("Plain", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Compile Remove=\"Probe/**\" /></ItemGroup></Project>");

        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs([], ["src/Linking/Linking.csproj", "src/Plain/Plain.csproj"], [linking, plain], [linking, plain]), [], _repo.Path);

        Assert.Equal([linking], set.Projects);
    }

    [Fact]
    public void A_production_project_whose_file_cannot_be_parsed_is_forced()
    {
        string broken = Production("Broken", "this is <not xml");

        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs([], ["src/Broken/Broken.csproj"], [broken], [broken]), [], _repo.Path);

        Assert.Equal([broken], set.Projects);
    }

    [Fact]
    public void The_set_is_sorted_and_holds_each_project_once()
    {
        string b = Production("B");
        string a = Production("A");
        TestProject test = TestProjectOf("Z.Tests", "medium");

        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs(["src/A/Code.cs", "src/A/More.cs", "src/B/Code.cs"], ["src/A/A.csproj", "src/B/B.csproj"], [b, a], [b, a]),
            [test, test], _repo.Path);

        Assert.Equal([a, b, test.ProjectPath], set.Projects);
    }

    [Fact]
    public void A_forced_project_without_a_Csc_record_is_an_evidence_problem_and_one_with_a_record_is_not()
    {
        string withRecord = Production("Recorded");
        string without = Production("Silent");
        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs(["src/Recorded/Code.cs", "src/Silent/Code.cs"], ["src/Recorded/Recorded.csproj", "src/Silent/Silent.csproj"], [withRecord, without], [withRecord, without]),
            [], _repo.Path);
        CscEvidenceIndex index = CscEvidenceIndex.Build([EvidenceFactory.Record(EvidenceFactory.CompiledProject(withRecord, "Code.cs"))]);

        List<ToolProblem> problems = set.MissingEvidence(index, _repo.Path);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.Contains("src/Silent/Silent.csproj", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_index_is_a_problem_for_every_forced_project()
    {
        string a = Production("A");
        string b = Production("B");
        ForcedCscSet set = ForcedCscSet.Compute(
            Inputs(["src/A/Code.cs", "src/B/Code.cs"], ["src/A/A.csproj", "src/B/B.csproj"], [a, b], [a, b]), [], _repo.Path);

        Assert.Equal(2, set.MissingEvidence(CscEvidenceIndex.Empty, _repo.Path).Count);
    }

    private static bool Has(string[] arguments, string value)
        => arguments.Any(a => string.Equals(a, value, StringComparison.Ordinal));

    [Fact]
    public void The_evidence_build_stays_no_incremental()
    {
        string[] arguments = TestBuild.BuildArguments("/x/A.sln", "/r/evidence-001.json", BuildKind.Evidence);

        Assert.True(Has(arguments, "--no-incremental"));
        Assert.False(Has(arguments, "-t:Rebuild"));
        Assert.False(Has(arguments, "--no-dependencies"));
    }

    [Fact]
    public void The_incremental_build_neither_forces_nor_rebuilds()
    {
        string[] arguments = TestBuild.BuildArguments("/x/A.csproj", "/r/evidence-001.json", BuildKind.Incremental);

        Assert.False(Has(arguments, "--no-incremental"));
        Assert.False(Has(arguments, "-t:Rebuild"));
        Assert.Contains(arguments, static a => a.StartsWith("-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger,", StringComparison.Ordinal));
    }

    [Fact]
    public void The_forced_rebuild_rebuilds_the_one_project_without_its_references()
    {
        string[] arguments = TestBuild.BuildArguments("/x/A.csproj", "/r/evidence-002.json", BuildKind.ForcedRebuild);

        Assert.True(Has(arguments, "-t:Rebuild"));
        Assert.True(Has(arguments, "--no-dependencies"));
        Assert.False(Has(arguments, "--no-incremental"));
        Assert.EndsWith(";/r/evidence-002.json", arguments[^1], StringComparison.Ordinal);
    }

    // #1369 S4-1b: every kind of build step runs --no-restore. The run's sandboxed restore (TestRestore) restored the graph
    // target, which covers every project the run builds; an implicit restore here would run the repository's restore-time
    // targets again on the host and write the host's packages root. Vacuity: on 3f0d7ebe1 no kind carries --no-restore, so
    // every row fails there.
    [Theory]
    [InlineData(nameof(BuildKind.Evidence))]
    [InlineData(nameof(BuildKind.Incremental))]
    [InlineData(nameof(BuildKind.ForcedRebuild))]
    public void Every_build_kind_runs_without_an_implicit_restore(string kind)
    {
        string[] arguments = TestBuild.BuildArguments("/x/A.csproj", "/r/evidence-001.json", Enum.Parse<BuildKind>(kind));

        _ = Assert.Single(arguments, static a => string.Equals(a, "--no-restore", StringComparison.Ordinal));
    }

    // #1369 S4-2b review minor 2: the sandboxed build names its logger in the tool directory its plan binds, so a given
    // `loggerAssemblyPath` is the logger argument's assembly, the record path after it; without one the argument keeps
    // TestBuild.LoggerAssemblyPath. Vacuity: on 9033bcc4f BuildArguments has no loggerAssemblyPath parameter (the row does
    // not compile).
    [Theory]
    [InlineData("/bound/tool/Sy11a.Gate.BuildLogger.dll")]
    [InlineData(null)]
    public void The_logger_argument_names_the_given_logger_assembly_or_the_tools_own(string? loggerAssemblyPath)
    {
        string[] arguments = TestBuild.BuildArguments("/x/A.csproj", "/r/evidence-001.json", BuildKind.Evidence, loggerAssemblyPath);

        string expected = "-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger," + (loggerAssemblyPath ?? TestBuild.LoggerAssemblyPath) + ";/r/evidence-001.json";
        Assert.Equal(expected, Assert.Single(arguments, static a => a.StartsWith("-logger:", StringComparison.Ordinal)), StringComparer.Ordinal);
    }
}
