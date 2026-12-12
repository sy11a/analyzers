using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

[Collection("Console")]
public sealed class MutationSelectionStepTests
{
    private const string ProductionDirectory = "src/Prod";

    // Lines: 3-8 Hard (CC 3), 9 Easy (CC 1).
    private const string Calc = """
        public class Calc
        {
            public int Hard(int x)
            {
                if (x > 1) { return 1; }
                if (x < 0) { return 2; }
                return 0;
            }
            public int Easy() => 1;
        }
        """;

    // Lines 3-7 M (CC 2). A record is a type declaration only from C# 9; before that the text parses as
    // top-level statements and the complexity spans both M and N (3).
    private const string Record = """
        public record R(int X)
        {
            public int M(int x)
            {
                if (x > 0) { return 1; }
                return 0;
            }

            public int N(int x)
            {
                if (x < 0) { return 2; }
                return 0;
            }
        }
        """;

    private static TestProjectFacts Facts(
        string csproj,
        string targetFrameworks = "",
        string langVersion = "",
        string targetFramework = "") =>
        new(csproj, "true", "false", "small", "x.dll", targetFrameworks, langVersion, targetFramework);

    private static MutantResult Survivor(string file, int line) =>
        new(file, line, 1, line, 5, "Survived", "Arithmetic", "a", "b", ["T.Test"]);

    private static MutationRunResult Run(params MutantResult[] mutants) =>
        new("tests/T/T.csproj", "src/Prod/Prod.csproj", "small", mutants);

    private static ChangedLines WholeFile(string path) =>
        new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal) { [path] = new ChangedFileLines(WholeFile: true, []) }, NoRepositoryRoot.Value);

    private static string WriteProject(TempDirectory temp)
    {
        _ = temp.WriteFile("src/Prod/Calc.cs", Calc);
        return temp.WriteFile("src/Prod/Prod.csproj", "<Project />");
    }

    // The summary row of the one pair the runs came from.
    private static MutationRunSummary[] Summaries(IReadOnlyList<MutationRunResult> runs) =>
        [new MutationRunSummary("tests/T/T.csproj", "src/Prod/Prod.csproj", "small", runs.Sum(static r => r.Mutants.Count), Killed: 0, Survived: 0, NoCoverage: 0, Timeout: 0, Score: null)];

    // The production project's directory, by its project file.
    private static Dictionary<string, string> Directories(string csproj) => new(StringComparer.Ordinal) { [csproj] = ProductionDirectory };

    [Fact]
    public async Task Module_scores_group_the_mutants_by_the_enclosing_namespaceAsync()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("src/Prod/Calc.cs", "namespace Acme.Core\n{\n    public class Calc { }\n}\n");
        string csproj = temp.WriteFile("src/Prod/Prod.csproj", "<Project />");
        MutationRunResult run = Run(
            MutationFixtures.Mutant("src/Prod/Calc.cs", 3, "Killed"),
            MutationFixtures.Mutant("src/Prod/Calc.cs", 3, "Survived"),
            MutationFixtures.Mutant("src/Prod/Calc.cs", 3, "Killed"),
            MutationFixtures.Mutant("src/Prod/Calc.cs", 3, "Ignored"));

        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [],
            [MutationFixtures.Module("Core", "Acme.Core")],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        MutationModuleScore score = Assert.Single(result.ModuleScores);
        Assert.Equal("Core", score.Module);
        Assert.Equal(3, score.Mutants);
        Assert.Equal(2.0 / 3.0, score.Score);
    }

    [Fact]
    public async Task Without_manifest_modules_the_module_scores_are_emptyAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);

        MutationRunResult run = Run(Survivor("src/Prod/Calc.cs", 5));
        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Empty(result.ModuleScores);
    }

    [Fact]
    public async Task Survivors_are_ranked_by_the_real_method_complexityAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        MutationRunResult run = Run(
            Survivor("src/Prod/Calc.cs", 9),
            Survivor("src/Prod/Calc.cs", 5),
            Survivor("src/Prod/Calc.cs", 1),
            Survivor("src/Elsewhere/X.cs", 2));

        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [Facts(csproj, langVersion: "latest")],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(
            [("src/Prod/Calc.cs", 5, 3), ("src/Prod/Calc.cs", 9, 1), ("src/Prod/Calc.cs", 1, 0)],
            [.. result.Survivors.Select(static s => (s.File, s.StartLine, s.MethodComplexity))]);
        // The survivor in src/Elsewhere/X.cs lies outside the diff (only Calc.cs changed): neither listed nor counted.
        Assert.Equal(3, result.Counts.SurvivedMutants);
        Assert.Equal(3, result.Counts.SurvivedLines);
        Assert.Equal(0, result.Counts.DroppedByCap);
        Assert.Equal(["tests/Large.csproj"], result.SkippedLarge);
        _ = Assert.Single(result.RunSummaries);
    }

    [Fact]
    public async Task Missing_project_assets_adds_the_unrestored_noteAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);

        MutationRunResult run = Run(Survivor("src/Prod/Calc.cs", 5));
        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        string note = Assert.Single(result.Notes);
        Assert.StartsWith("src/Prod: not restored", note, StringComparison.Ordinal);
        Assert.Equal(3, Assert.Single(result.Survivors).MethodComplexity);
    }

    [Fact]
    public async Task Restored_project_has_no_note_and_reads_existing_package_assetsAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        string packages = temp.Combine("packages");
        _ = Directory.CreateDirectory(Path.Combine(packages, "p", "1.0.0", "lib"));
        File.Copy(typeof(MutateOutput).Assembly.Location, Path.Combine(packages, "p", "1.0.0", "lib", "P.dll"));
        string assets = $$"""
            {
              "targets": { "net10.0": { "P/1.0.0": { "type": "package", "compile": {
                "lib/P.dll": {}, "lib/Missing.dll": {} } } } },
              "libraries": { "P/1.0.0": { "type": "package", "path": "p/1.0.0" } },
              "packageFolders": { {{JsonSerializer.Serialize(Path.Combine(temp.Path, "nowhere"))}}: {}, {{JsonSerializer.Serialize(packages)}}: {} }
            }
            """;
        _ = temp.WriteFile("src/Prod/obj/project.assets.json", assets);
        TestProjectFacts fact = Facts(csproj, targetFrameworks: " ;net10.0;net8.0");

        MutationRunResult run = Run(Survivor("src/Prod/Calc.cs", 5));
        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [fact],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Empty(result.Notes);
        Assert.Equal(3, Assert.Single(result.Survivors).MethodComplexity);
    }

    [Fact]
    public async Task Assets_without_a_matching_framework_count_as_unrestoredAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        _ = temp.WriteFile(
            "src/Prod/obj/project.assets.json",
            """{ "targets": { "net10.0": {} }, "libraries": {} }""");
        TestProjectFacts fact = Facts(csproj, targetFrameworks: "net6.0");

        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [],
            Summaries([]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [fact],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        _ = Assert.Single(result.Notes);
        Assert.Empty(result.Survivors);
    }

    [Fact]
    public async Task Facts_without_target_frameworks_fall_back_to_the_first_targetAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        TestProjectFacts fact = Facts(csproj, targetFrameworks: "  ");
        TestProjectFacts duplicate = Facts(csproj, targetFrameworks: "net8.0");

        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [],
            Summaries([]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [fact, duplicate],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task The_language_version_comes_from_the_factsAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        _ = temp.WriteFile("src/Prod/Calc.cs", Record);
        MutationRunResult run = Run(Survivor("src/Prod/Calc.cs", 5));

        MutationSelectionResult? csharp8 = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [Facts(csproj, langVersion: "8.0")],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);
        MutationSelectionResult? csharp9 = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [Facts(csproj, langVersion: "9.0")],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(csharp8);
        Assert.NotNull(csharp9);
        Assert.Equal(3, Assert.Single(csharp8.Survivors).MethodComplexity);
        Assert.Equal(2, Assert.Single(csharp9.Survivors).MethodComplexity);
    }

    [Fact]
    public async Task Without_facts_the_language_version_falls_back_to_latestAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        _ = temp.WriteFile("src/Prod/Calc.cs", Record);

        MutationRunResult run = Run(Survivor("src/Prod/Calc.cs", 5));
        MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(2, Assert.Single(result.Survivors).MethodComplexity);
    }

    [Fact]
    public async Task The_target_framework_from_the_facts_picks_the_assets_targetAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        string packages = temp.Combine("packages");
        _ = Directory.CreateDirectory(Path.Combine(packages, "p", "1.0.0", "lib"));
        File.Copy(typeof(MutateOutput).Assembly.Location, Path.Combine(packages, "p", "1.0.0", "lib", "P.dll"));
        string assets = $$"""
            {
              "targets": { "net8.0": { "P/1.0.0": { "type": "package", "compile": { "lib/P.dll": {} } } } },
              "libraries": { "P/1.0.0": { "type": "package", "path": "p/1.0.0" } },
              "packageFolders": { {{JsonSerializer.Serialize(packages)}}: {} }
            }
            """;
        _ = temp.WriteFile("src/Prod/obj/project.assets.json", assets);
        MutationRunResult run = Run(Survivor("src/Prod/Calc.cs", 5));

        // The single targetFramework wins over the first entry of targetFrameworks (net10.0, absent from the assets).
        MutationSelectionResult? named = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [Facts(csproj, targetFrameworks: "net10.0;net8.0", targetFramework: "net8.0")],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);
        MutationSelectionResult? fallback = await MutationSelectionStep.RunAsync(
            [run],
            Summaries([run]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [Facts(csproj, targetFrameworks: "net10.0;net8.0")],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

        Assert.NotNull(named);
        Assert.NotNull(fallback);
        Assert.Empty(named.Notes);
        _ = Assert.Single(fallback.Notes);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Unreadable_source_is_a_tool_failureAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        string source = temp.Combine("src", "Prod", "Calc.cs");
        File.SetUnixFileMode(source, UnixFileMode.None);
        try
        {
            MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [],
            Summaries([]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

            if (result is not null)
            {
                Assert.Skip("running with privileges that ignore file modes");
            }

            Assert.Null(result);
        }
        finally
        {
            File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Unreadable_project_assets_count_as_unrestoredAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        string assets = temp.WriteFile("src/Prod/obj/project.assets.json", "{}");
        File.SetUnixFileMode(assets, UnixFileMode.None);
        try
        {
            MutationSelectionResult? result = await MutationSelectionStep.RunAsync(
            [],
            Summaries([]),
            ["tests/Large.csproj"],
            Directories(csproj),
            [],
            [],
            WholeFile("src/Prod/Calc.cs"),
            temp.Path,
            TestContext.Current.CancellationToken);

            Assert.NotNull(result);
            _ = Assert.Single(result.Notes);
        }
        finally
        {
            File.SetUnixFileMode(assets, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task Whole_scope_ranks_a_survivor_in_an_unchanged_method_that_the_affected_scope_dropsAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        MutationRunResult run = Run(Survivor("src/Prod/Calc.cs", 5));
        Dictionary<string, string> directories = new(StringComparer.Ordinal) { [csproj] = ProductionDirectory };
        ChangedLines onlyEasy = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["src/Prod/Calc.cs"] = new ChangedFileLines(WholeFile: false, [new ChangedLineRange(9, 9)]),
        }, NoRepositoryRoot.Value);

        MutationSelectionResult? affected = await MutationSelectionStep.RunAsync([run], [], [], directories, [], [], changedLines: onlyEasy, temp.Path, TestContext.Current.CancellationToken);
        MutationSelectionResult? whole = await MutationSelectionStep.RunAsync([run], [], [], directories, [], [], changedLines: null, temp.Path, TestContext.Current.CancellationToken);

        Assert.NotNull(affected);
        Assert.NotNull(whole);
        // Line 5 is outside the changed line 9: the affected scope neither lists nor counts it.
        Assert.Empty(affected.Survivors);
        Assert.Equal(0, affected.Counts.SurvivedMutants);
        Assert.Equal(0, affected.Counts.SurvivedLines);
        Assert.Equal(3, Assert.Single(whole.Survivors).MethodComplexity);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Whole_scope_unreadable_source_prints_the_labelled_line_and_failsAsync()
    {
        using TempDirectory temp = new();
        string csproj = WriteProject(temp);
        string source = temp.Combine("src", "Prod", "Calc.cs");
        Dictionary<string, string> directories = new(StringComparer.Ordinal) { [csproj] = ProductionDirectory };
        File.SetUnixFileMode(source, UnixFileMode.None);
        try
        {
            (MutationSelectionResult? result, string stderr) = await StderrCapture.RunAsync(
                async () => await MutationSelectionStep.RunAsync([Run()], [], [], directories, [], [], changedLines: null, temp.Path, TestContext.Current.CancellationToken));

            if (result is not null)
            {
                Assert.Skip("running with privileges that ignore file modes");
            }

            Assert.StartsWith("sy11a-test: could not read sources for src/Prod: ", stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task Null_arguments_throwAsync()
    {
        using TempDirectory temp = new();
        CancellationToken ct = TestContext.Current.CancellationToken;
        Dictionary<string, string> directories = [with(StringComparer.Ordinal)];
        ChangedLines changed = WholeFile("x.cs");

        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MutationSelectionStep.RunAsync(runs: null!, [], [], directories, [], [], changed, temp.Path, ct));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MutationSelectionStep.RunAsync([], runSummaries: null!, [], directories, [], [], changed, temp.Path, ct));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MutationSelectionStep.RunAsync([], [], skippedLarge: null!, directories, [], [], changed, temp.Path, ct));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MutationSelectionStep.RunAsync([], [], [], productionDirectories: null!, [], [], changed, temp.Path, ct));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MutationSelectionStep.RunAsync([], [], [], directories, facts: null!, [], changed, temp.Path, ct));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MutationSelectionStep.RunAsync([], [], [], directories, [], manifestModules: null!, changed, temp.Path, ct));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await MutationSelectionStep.RunAsync([], [], [], directories, [], [], changed, repositoryRoot: null!, ct));
    }

    [Fact]
    public void FilterToChangedLines_WithoutChangedLines_ReturnsTheRunsUnchanged()
    {
        IReadOnlyList<MutationRunResult> runs = [Run(Survivor("src/Prod/Calc.cs", 5))];

        Assert.Same(runs, MutationSelectionStep.FilterToChangedLines(runs, changedLines: null));
    }

    [Fact]
    public void FilterToChangedLines_KeepsMutantsOnChangedLinesAndDropsTheRest()
    {
        ChangedLines changed = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["src/Prod/Calc.cs"] = new ChangedFileLines(WholeFile: false, [new ChangedLineRange(9, 9)]),
        }, NoRepositoryRoot.Value);
        MutantResult onChanged = Survivor("src/Prod/Calc.cs", 9);
        MutationRunResult run = Run(onChanged, Survivor("src/Prod/Calc.cs", 5), Survivor("src/Elsewhere/X.cs", 9));

        MutationRunResult filtered = Assert.Single(MutationSelectionStep.FilterToChangedLines([run], changed));

        Assert.Same(onChanged, Assert.Single(filtered.Mutants));
        Assert.Equal((run.TestProject, run.ProductionProject, run.Tier), (filtered.TestProject, filtered.ProductionProject, filtered.Tier));
    }

    [Fact]
    public void FilterToChangedLines_KeepsARunWhoseMutantsAllDropAsAnEmptyRun()
    {
        MutationRunResult run = Run(Survivor("src/Elsewhere/X.cs", 9));

        MutationRunResult filtered = Assert.Single(MutationSelectionStep.FilterToChangedLines([run], WholeFile("src/Prod/Calc.cs")));

        Assert.Empty(filtered.Mutants);
        Assert.Equal(run.TestProject, filtered.TestProject);
    }
}
