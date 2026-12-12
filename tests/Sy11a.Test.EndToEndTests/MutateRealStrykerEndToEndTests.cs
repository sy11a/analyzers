using System.Text.Json.Nodes;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// `sy11a-test mutate --affected` end to end with the real pinned dotnet-stryker (R-098): one run on the small test
/// project, in the bubblewrap sandbox, read by several tests. See <see cref="RealStrykerRun"/> for the change.
/// </summary>
// The class runs the real Stryker; local-ci runs it as its own step.
[Trait("Category", "RealStryker")]
[Collection("Mutate")]
public sealed class MutateRealStrykerEndToEndTests : IClassFixture<RealStrykerRun>
{
    private readonly RealStrykerRun _real;

    public MutateRealStrykerEndToEndTests(RealStrykerRun real) => _real = real;

    [Fact]
    public void The_run_completes_and_prints_the_markdown_report_then_the_json_path()
    {
        CheckRun run = _real.Run;

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.StartsWith("## Mutation testing (report only)", run.Output, StringComparison.Ordinal);
        Assert.Contains("### Survivors", run.Output, StringComparison.Ordinal);
        string[] lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("json: " + _real.JsonPath, lines[^1]);
        Assert.True(File.Exists(_real.JsonPath), run.Describe());
        Assert.EndsWith(Path.Combine("artifacts", "sy11a-test", "mutate.json"), _real.JsonPath, StringComparison.Ordinal);
    }

    [Fact]
    public void The_header_names_the_head_and_the_base()
    {
        JsonNode json = Json();

        Assert.Equal(_real.Head, (string?)json["head"]);
        Assert.Equal(_real.BaseSha, (string?)json["base"]);
        Assert.Equal("origin/master", (string?)json["baseRef"]);
        Assert.NotEqual(_real.Head, _real.BaseSha, StringComparer.Ordinal);
    }

    [Fact]
    public void One_run_for_the_small_test_project_with_killed_and_survived_mutants()
    {
        JsonNode run = SingleRun();

        Assert.Equal("Lib.SmallTests", (string?)run["testProject"]);
        Assert.Equal("Lib.csproj", (string?)run["productionProject"]);
        Assert.Equal("small", (string?)run["tier"]);
        int killed = (int)run["killed"]!;
        int survived = (int)run["survived"]!;
        Assert.True(killed >= 1, run.ToJsonString());
        Assert.True(survived >= 1, run.ToJsonString());
        Assert.Equal(0, (int)run["noCoverage"]!);
        // The mutants Stryker could not compile (CompileError) are in `mutants` but in no score.
        Assert.True((int)run["mutants"]! >= killed + survived + (int)run["timeout"]!, run.ToJsonString());
        double score = (double)run["score"]!;
        Assert.InRange(score, double.Epsilon, 1 - double.Epsilon);
    }

    // The line filter: Add and NetProbe have mutants too (Add is not even covered), but only the changed line is mutated.
    [Fact]
    public void Only_the_changed_line_is_mutated()
    {
        JsonNode json = Json();
        JsonNode run = SingleRun();

        JsonNode[] survivors = Survivors(json);
        Assert.All(survivors, s =>
        {
            Assert.Equal(RealStrykerRun.ProductionFile, (string?)s["file"]);
            Assert.Equal(RealStrykerRun.ChangedLine, (int)s["startLine"]!);
        });
        Assert.Equal(0, (int)run["noCoverage"]!);
        Assert.Equal(0, (int)json["counts"]!["noFastTest"]!);
    }

    // One survivor per line, though two mutants survive on it (`+ 0` and `- 0` change nothing).
    [Fact]
    public void One_survivor_is_listed_for_the_line_whatever_the_number_of_surviving_mutants()
    {
        JsonNode json = Json();

        JsonNode survivor = Assert.Single(Survivors(json));
        JsonNode counts = json["counts"]!;
        Assert.Equal(2, (int)counts["survivedMutants"]!);
        Assert.Equal(1, (int)counts["survivedLines"]!);
        Assert.Equal(0, (int)counts["droppedByCap"]!);
        Assert.Equal("Arithmetic mutation", (string?)survivor["mutator"]);
        Assert.Equal(2, (int)survivor["methodComplexity"]!);
        Assert.NotEmpty((string?)survivor["originalText"] ?? string.Empty);
        Assert.NotEmpty((string?)survivor["replacement"] ?? string.Empty);
        string[] covering = [.. survivor["coveringTests"]!.AsArray().Select(t => (string)t!)];
        Assert.NotEmpty(covering);
        Assert.Contains(covering, name => name.Contains("Scale", StringComparison.Ordinal));
    }

    [Fact]
    public void The_manifest_module_gets_the_score_of_the_run()
    {
        JsonNode json = Json();
        JsonNode run = SingleRun();

        JsonNode module = Assert.Single(json["modules"]!.AsArray())!;
        Assert.Equal("probe", (string?)module["module"]);
        // The module counts the mutants that have a verdict, the ones the run's score is made of.
        Assert.Equal(
            (int)run["killed"]! + (int)run["survived"]! + (int)run["noCoverage"]! + (int)run["timeout"]!,
            (int)module["mutants"]!);
        Assert.Equal((double)run["score"]!, (double)module["score"]!);
        Assert.Empty(json["skippedLarge"]!.AsArray());
    }

    private JsonNode Json()
    {
        Assert.True(_real.Json is not null, _real.Run.Describe());
        return _real.Json;
    }

    private JsonNode SingleRun() => Assert.Single(Json()["runs"]!.AsArray())!;

    private static JsonNode[] Survivors(JsonNode json) => [.. json["survivors"]!.AsArray().Select(s => s!)];
}
