using System.Text;
using System.Text.Json;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class MutateOutputTests
{
    private static readonly SelectedSurvivor[] _survivors =
    [
        new("src/A.cs", 10, 5, 10, 10, "Arithmetic", "a + b", "a - b", ["T.One", "T.Two"], 7),
        new("src/B.cs", 3, 1, 4, 2, "Block", "x \"q\"", string.Empty, [], 0),
    ];

    private static readonly SurvivorCounts _counts = new(SurvivedMutants: 5, SurvivedLines: 2, DroppedByCap: 1, NoFastTest: 3);

    private static readonly string[] _notes = ["src/A: not restored"];

    private static readonly MutationRunSummary[] _runs =
        [new("tests/T.csproj", "src/A/A.csproj", "small", Mutants: 42, Killed: 20, Survived: 10, NoCoverage: 5, Timeout: 5, Score: 25.0 / 40.0)];

    private static readonly MutationModuleScore[] _modules = [new("Core", Score: 0.75, Mutants: 8), new("Web", Score: null, Mutants: 0)];

    private static readonly string[] _skippedLarge = ["tests/Large.csproj"];

    private static byte[] Write(
        string? baseSha = MutationFixtures.Base,
        string? baseRef = "origin/master",
        IReadOnlyList<SelectedSurvivor>? survivors = null,
        IReadOnlyList<string>? notes = null,
        IReadOnlyList<MutationRunSummary>? runs = null,
        IReadOnlyList<MutationModuleScore>? modules = null,
        IReadOnlyList<string>? skippedLarge = null)
    {
        using MemoryStream stream = new();
        MutateOutput.Write(
            stream,
            MutationFixtures.Head,
            baseSha,
            baseRef,
            survivors ?? _survivors,
            _counts,
            notes ?? _notes,
            runs ?? _runs,
            modules ?? _modules,
            skippedLarge ?? _skippedLarge);
        return stream.ToArray();
    }

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(static p => p.Name)];

    [Fact]
    public void The_top_level_properties_come_in_the_contract_order()
    {
        using JsonDocument document = JsonDocument.Parse(Write());

        Assert.Equal(
            ["head", "base", "baseRef", "survivors", "counts", "notes", "runs", "modules", "skippedLarge"],
            Names(document.RootElement));
    }

    [Fact]
    public void There_is_no_preliminary_property()
    {
        string json = Encoding.UTF8.GetString(Write());

        Assert.DoesNotContain("preliminary", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Head_base_and_base_ref_carry_the_given_values()
    {
        using JsonDocument document = JsonDocument.Parse(Write());
        JsonElement root = document.RootElement;

        Assert.Equal(MutationFixtures.Head, root.GetProperty("head").GetString());
        Assert.Equal(MutationFixtures.Base, root.GetProperty("base").GetString());
        Assert.Equal("origin/master", root.GetProperty("baseRef").GetString());
    }

    [Fact]
    public void A_null_base_and_base_ref_are_written_as_json_null()
    {
        using JsonDocument document = JsonDocument.Parse(Write(baseSha: null, baseRef: null));
        JsonElement root = document.RootElement;

        Assert.Equal(JsonValueKind.Null, root.GetProperty("base").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("baseRef").ValueKind);
    }

    [Fact]
    public void A_survivor_carries_its_fields_in_order()
    {
        using JsonDocument document = JsonDocument.Parse(Write());
        JsonElement survivors = document.RootElement.GetProperty("survivors");

        Assert.Equal(2, survivors.GetArrayLength());
        JsonElement first = survivors[0];
        Assert.Equal(
            ["file", "startLine", "startColumn", "endLine", "endColumn", "mutator", "originalText", "replacement", "coveringTests", "methodComplexity"],
            Names(first));
        Assert.Equal("src/A.cs", first.GetProperty("file").GetString());
        Assert.Equal(10, first.GetProperty("startLine").GetInt32());
        Assert.Equal(5, first.GetProperty("startColumn").GetInt32());
        Assert.Equal(10, first.GetProperty("endLine").GetInt32());
        Assert.Equal(10, first.GetProperty("endColumn").GetInt32());
        Assert.Equal("Arithmetic", first.GetProperty("mutator").GetString());
        Assert.Equal("a + b", first.GetProperty("originalText").GetString());
        Assert.Equal("a - b", first.GetProperty("replacement").GetString());
        Assert.Equal(["T.One", "T.Two"], [.. first.GetProperty("coveringTests").EnumerateArray().Select(static e => e.GetString())]);
        Assert.Equal(7, first.GetProperty("methodComplexity").GetInt32());
        Assert.Equal("x \"q\"", survivors[1].GetProperty("originalText").GetString());
        Assert.Equal(0, survivors[1].GetProperty("coveringTests").GetArrayLength());
    }

    [Fact]
    public void Counts_carry_the_four_counters_in_order()
    {
        using JsonDocument document = JsonDocument.Parse(Write());
        JsonElement counts = document.RootElement.GetProperty("counts");

        Assert.Equal(["survivedMutants", "survivedLines", "droppedByCap", "noFastTest"], Names(counts));
        Assert.Equal(5, counts.GetProperty("survivedMutants").GetInt32());
        Assert.Equal(2, counts.GetProperty("survivedLines").GetInt32());
        Assert.Equal(1, counts.GetProperty("droppedByCap").GetInt32());
        Assert.Equal(3, counts.GetProperty("noFastTest").GetInt32());
    }

    [Fact]
    public void A_run_carries_its_fields_in_order_with_the_score_last()
    {
        using JsonDocument document = JsonDocument.Parse(Write());
        JsonElement run = document.RootElement.GetProperty("runs")[0];

        Assert.Equal(
            ["testProject", "productionProject", "tier", "mutants", "tested", "killed", "survived", "noCoverage", "timeout", "score"],
            Names(run));
        Assert.Equal("tests/T.csproj", run.GetProperty("testProject").GetString());
        Assert.Equal("src/A/A.csproj", run.GetProperty("productionProject").GetString());
        Assert.Equal("small", run.GetProperty("tier").GetString());
        Assert.Equal(42, run.GetProperty("mutants").GetInt32());
        Assert.Equal(40, run.GetProperty("tested").GetInt32());
        Assert.Equal(20, run.GetProperty("killed").GetInt32());
        Assert.Equal(10, run.GetProperty("survived").GetInt32());
        Assert.Equal(5, run.GetProperty("noCoverage").GetInt32());
        Assert.Equal(5, run.GetProperty("timeout").GetInt32());
        Assert.Equal(0.625, run.GetProperty("score").GetDouble());
    }

    [Fact]
    public void Tested_excludes_the_ignored_mutants_while_mutants_counts_them()
    {
        MutationRunSummary[] runs = [new("t", "p", "small", Mutants: 16, Killed: 5, Survived: 2, NoCoverage: 1, Timeout: 0, Score: 5.0 / 8.0)];

        using JsonDocument document = JsonDocument.Parse(Write(runs: runs));
        JsonElement run = document.RootElement.GetProperty("runs")[0];

        Assert.Equal(16, run.GetProperty("mutants").GetInt32());
        Assert.Equal(8, run.GetProperty("tested").GetInt32());
    }

    [Fact]
    public void A_null_run_score_is_written_as_json_null()
    {
        MutationRunSummary[] runs = [new("t", "p", "small", Mutants: 0, Killed: 0, Survived: 0, NoCoverage: 0, Timeout: 0, Score: null)];

        using JsonDocument document = JsonDocument.Parse(Write(runs: runs));

        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("runs")[0].GetProperty("score").ValueKind);
    }

    [Fact]
    public void A_module_carries_its_fields_in_order()
    {
        using JsonDocument document = JsonDocument.Parse(Write());
        JsonElement module = document.RootElement.GetProperty("modules")[0];

        Assert.Equal(["module", "score", "mutants"], Names(module));
        Assert.Equal("Core", module.GetProperty("module").GetString());
        Assert.Equal(0.75, module.GetProperty("score").GetDouble());
        Assert.Equal(8, module.GetProperty("mutants").GetInt32());
    }

    [Fact]
    public void A_null_module_score_is_written_as_json_null()
    {
        using JsonDocument document = JsonDocument.Parse(Write());

        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("modules")[1].GetProperty("score").ValueKind);
    }

    [Fact]
    public void Notes_and_skipped_large_are_string_arrays()
    {
        using JsonDocument document = JsonDocument.Parse(Write());
        JsonElement root = document.RootElement;

        Assert.Equal("src/A: not restored", root.GetProperty("notes")[0].GetString());
        Assert.Equal("tests/Large.csproj", root.GetProperty("skippedLarge")[0].GetString());
    }

    [Fact]
    public void Empty_collections_are_written_as_empty_arrays()
    {
        using JsonDocument document = JsonDocument.Parse(Write(survivors: [], notes: [], runs: [], modules: [], skippedLarge: []));
        JsonElement root = document.RootElement;

        Assert.Equal(0, root.GetProperty("survivors").GetArrayLength());
        Assert.Equal(0, root.GetProperty("notes").GetArrayLength());
        Assert.Equal(0, root.GetProperty("runs").GetArrayLength());
        Assert.Equal(0, root.GetProperty("modules").GetArrayLength());
        Assert.Equal(0, root.GetProperty("skippedLarge").GetArrayLength());
    }

    [Fact]
    public void The_same_input_gives_byte_identical_output()
        => Assert.Equal(Write(), Write());

    [Fact]
    public void The_stream_stays_open_after_writing()
    {
        using MemoryStream stream = new();

        MutateOutput.Write(stream, MutationFixtures.Head, baseSha: null, baseRef: null, _survivors, _counts, _notes, _runs, _modules, _skippedLarge);

        Assert.True(stream.CanWrite);
    }

    [Fact]
    public void Null_arguments_throw()
    {
        using MemoryStream stream = new();
        const string head = MutationFixtures.Head;

        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(outputStream: null!, head, baseSha: null, baseRef: null, [], _counts, [], [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(stream, head: null!, baseSha: null, baseRef: null, [], _counts, [], [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(stream, head, baseSha: null, baseRef: null, survivors: null!, _counts, [], [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(stream, head, baseSha: null, baseRef: null, [], counts: null!, [], [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(stream, head, baseSha: null, baseRef: null, [], _counts, notes: null!, [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(stream, head, baseSha: null, baseRef: null, [], _counts, [], runs: null!, [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(stream, head, baseSha: null, baseRef: null, [], _counts, [], [], modules: null!, []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateOutput.Write(stream, head, baseSha: null, baseRef: null, [], _counts, [], [], [], skippedLarge: null!));
    }
}
