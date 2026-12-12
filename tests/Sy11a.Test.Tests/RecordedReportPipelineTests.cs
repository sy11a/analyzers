using System.Text.Json;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

// The self-test of `mutate` (R-098) on recorded Stryker reports: one small-tier and one medium-tier report of the same
// change, in the mutation-testing-report-schema shape Stryker 5 writes (recorded/*.json, copied to the output). The
// change touches Calc.cs lines 7-8 and 12 and Util.cs lines 5-6, so the reports hold the mutants of those lines only.
// What the two runs say together:
//   Calc:7  `x >= 1` survives in small, killed in medium (detected); `x - 1` survives in both.
//   Calc:8  `x <= 0` and `x + 1` survive in both (two survivors on one line).
//   Calc:12 `x - 2` survives in small and has no coverage in medium.
//   Util:5  `x / 2` has no coverage in both (no fast test reaches it); `x % 2` has none in small, killed in medium.
//   Util:6  `x != y` has no coverage in small and survives in medium.
// The pipeline is the one `mutate` runs: MutationReportReader -> SurvivorSelector -> MutateOutput.
public sealed class RecordedReportPipelineTests
{
    private const string Root = "/repo";

    private const string BaseRef = "origin/master";

    private static readonly string[] _changedFiles = ["src/Lib/Calc.cs", "src/Lib/Util.cs"];

    private static string Recorded(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "recorded", name));

    private static MutationRunResult Small() =>
        MutationReportReader.Read(Recorded("small-run.json"), "Lib.SmallTests", "Lib.csproj", "small", Root);

    private static MutationRunResult Medium() =>
        MutationReportReader.Read(Recorded("medium-run.json"), "Lib.MediumTests", "Lib.csproj", "medium", Root);

    // The complexity the production index would give: Hard (lines 5-10) is 3, everything else the recorded runs touch is 1.
    private static int ComplexityAt(string file, int line)
    {
        return (file, line) switch
        {
            ("src/Lib/Calc.cs", >= 5 and <= 10) => 3,
            ("src/Lib/Calc.cs" or "src/Lib/Util.cs", _) => 1,
            _ => 0,
        };
    }

    private static SurvivorSelection Select(int cap, params MutationRunResult[] runs) =>
        SurvivorSelector.Select(runs, static (file, line) => ComplexityAt(file, line), cap);

    private static MutationRunSummary Summary(MutationRunResult run)
    {
        MutationRunCounts.StatusCounts counts = MutationRunCounts.ByStatus(run.Mutants);
        return new MutationRunSummary(
            run.TestProject,
            run.ProductionProject,
            run.Tier,
            run.Mutants.Count,
            counts.Killed,
            counts.Survived,
            counts.NoCoverage,
            counts.Timeout,
            MutationRunCounts.Score(counts.Killed, counts.Timeout, counts.Survived, counts.NoCoverage));
    }

    // The JSON and the Markdown for the runs, the way `MutationOutputWriter` writes them.
    private static (byte[] Json, string Markdown) Output(int cap, params MutationRunResult[] runs)
    {
        SurvivorSelection selection = Select(cap, runs);
        SurvivorCounts counts = new(selection.SurvivedMutants, selection.SurvivedLines, selection.DroppedByCap, selection.NoFastTest);
        MutationRunSummary[] summaries = [.. runs.Select(static run => Summary(run))];

        using MemoryStream stream = new();
        MutateOutput.Write(stream, MutationFixtures.Head, MutationFixtures.Base, BaseRef, selection.Survivors, counts, [], summaries, [], []);
        string markdown = MutateMarkdownReport.Render(MutationFixtures.Head, MutationFixtures.Base, BaseRef, selection.Survivors, counts, summaries, [], [], []);
        return (stream.ToArray(), markdown);
    }

    private static string SourceOf(string recordedFile, string path)
    {
        using JsonDocument document = JsonDocument.Parse(Recorded(recordedFile));
        return document.RootElement.GetProperty("files").GetProperty(Root + "/" + path).GetProperty("source").GetString()!;
    }

    private static ChangedLines ChangedLinesOfTheChange()
    {
        return new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["src/Lib/Calc.cs"] = new(WholeFile: false, [new ChangedLineRange(7, 8), new ChangedLineRange(12, 12)]),
            ["src/Lib/Util.cs"] = new(WholeFile: false, [new ChangedLineRange(5, 6)]),
        }, NoRepositoryRoot.Value);
    }

    // The line filter is the `--mutate` ranges Stryker is given (R-091): every mutant of the recorded reports lies inside
    // the span of a changed range, and the spans leave the unchanged code (`return 0;`) out.
    [Theory]
    [InlineData("small-run.json")]
    [InlineData("medium-run.json")]
    public void Every_recorded_mutant_lies_inside_the_spans_of_the_changed_lines(string recordedFile)
    {
        ChangedLines changed = ChangedLinesOfTheChange();
        MutationRunResult run = MutationReportReader.Read(Recorded(recordedFile), "T", "Lib.csproj", "small", Root);

        foreach (string file in _changedFiles)
        {
            string source = SourceOf(recordedFile, file);
            ChangedFileLines lines = changed.Files[file];
            IReadOnlyList<(ChangedLineRange Range, int From, int To)> spans = MutateRanges.ComputeOffsets(source, lines.Ranges);
            IReadOnlyList<string> patterns = MutateRanges.BuildPatterns("src/Lib", file, lines, source);

            Assert.Equal(lines.Ranges.Count, patterns.Count);
            Assert.All(patterns, p => Assert.StartsWith("**/" + Path.GetFileName(file) + "{", p, StringComparison.Ordinal));
            Assert.All(spans, s => Assert.DoesNotContain("return 0", source[s.From..s.To], StringComparison.Ordinal));

            LineIndex index = LineIndex.Build(source);
            MutantResult[] mutants = [.. run.Mutants.Where(m => string.Equals(m.File, file, StringComparison.Ordinal))];
            Assert.NotEmpty(mutants);
            foreach (MutantResult mutant in mutants)
            {
                int start = index.LineStart(mutant.StartLine - 1) + mutant.StartColumn - 1;
                int end = index.LineStart(mutant.EndLine - 1) + mutant.EndColumn - 1;
                Assert.Contains(spans, s => start >= s.From && end <= s.To);
            }
        }
    }

    [Fact]
    public void The_reader_gives_the_mutants_of_the_changed_lines_with_their_original_text_and_covering_tests()
    {
        MutationRunResult small = Small();

        Assert.Equal(9, small.Mutants.Count);
        MutantResult first = small.Mutants[1];
        Assert.Equal(("src/Lib/Calc.cs", 7, "Arithmetic mutation", "x + 1", "x - 1", "Survived"), (first.File, first.StartLine, first.Mutator, first.OriginalText, first.Replacement, first.Status));
        Assert.Equal(["CalcTests.Hard_big"], first.CoveringTests);
        Assert.Equal("x == y", small.Mutants[^1].OriginalText);
        Assert.Equal(["Lib.SmallTests", "Lib.MediumTests"], [small.TestProject, Medium().TestProject]);
    }

    // One survivor per line, the first in mutator order (Arithmetic mutation before Equality mutation); a mutant killed in another run is no survivor.
    [Fact]
    public void One_survivor_is_listed_per_line_and_a_mutant_killed_in_any_run_is_not_listed()
    {
        SurvivorSelection selection = Select(10, Small(), Medium());

        Assert.Equal(
            [("src/Lib/Calc.cs", 7, "Arithmetic mutation", "x - 1"), ("src/Lib/Calc.cs", 8, "Arithmetic mutation", "x + 1"), ("src/Lib/Calc.cs", 12, "Arithmetic mutation", "x - 2"), ("src/Lib/Util.cs", 6, "Equality mutation", "x != y")],
            [.. selection.Survivors.Select(static s => (s.File, s.StartLine, s.Mutator, s.Replacement))]);
        Assert.Equal(5, selection.SurvivedMutants);
        Assert.Equal(4, selection.SurvivedLines);
        Assert.Equal(0, selection.DroppedByCap);
        Assert.DoesNotContain(selection.Survivors, s => string.Equals(s.Replacement, "x >= 1", StringComparison.Ordinal));
    }

    [Fact]
    public void Survivors_are_ranked_by_method_complexity_then_file_then_line()
    {
        SurvivorSelection selection = Select(10, Small(), Medium());

        Assert.Equal(
            [("src/Lib/Calc.cs", 7, 3), ("src/Lib/Calc.cs", 8, 3), ("src/Lib/Calc.cs", 12, 1), ("src/Lib/Util.cs", 6, 1)],
            [.. selection.Survivors.Select(static s => (s.File, s.StartLine, s.MethodComplexity))]);
    }

    [Theory]
    [InlineData(10, 4, 0)]
    [InlineData(4, 4, 0)]
    [InlineData(3, 3, 1)]
    [InlineData(2, 2, 2)]
    [InlineData(0, 0, 4)]
    public void The_cap_keeps_the_top_rows_and_counts_what_it_drops(int cap, int listed, int dropped)
    {
        SurvivorSelection selection = Select(cap, Small(), Medium());

        Assert.Equal(listed, selection.Survivors.Count);
        Assert.Equal(dropped, selection.DroppedByCap);
        Assert.Equal(5, selection.SurvivedMutants);
        Assert.Equal(4, selection.SurvivedLines);
        Assert.Equal(
            new[] { ("src/Lib/Calc.cs", 7), ("src/Lib/Calc.cs", 8), ("src/Lib/Calc.cs", 12), ("src/Lib/Util.cs", 6) }.Take(listed),
            selection.Survivors.Select(static s => (s.File, s.StartLine)));
    }

    // "No fast test reaches it": NoCoverage in every run that names the mutant. Counted, never listed.
    [Fact]
    public void The_mutant_no_run_covers_is_counted_and_never_listed()
    {
        SurvivorSelection both = Select(10, Small(), Medium());
        SurvivorSelection smallOnly = Select(10, Small());

        Assert.Equal(1, both.NoFastTest);
        Assert.DoesNotContain(both.Survivors, s => s.StartLine is 5 && string.Equals(s.File, "src/Lib/Util.cs", StringComparison.Ordinal));
        // In the small run alone, three Util mutants have no coverage (`x / 2`, `x % 2`, `x != y`): the medium run
        // kills one, makes one survive and leaves one uncovered.
        Assert.Equal(3, smallOnly.NoFastTest);
    }

    [Fact]
    public void The_same_recorded_reports_give_byte_identical_output_in_any_run_order()
    {
        (byte[] forwardJson, string forwardMarkdown) = Output(10, Small(), Medium());
        (byte[] againJson, string againMarkdown) = Output(10, Small(), Medium());
        (byte[] reversedJson, string reversedMarkdown) = Output(10, Medium(), Small());

        Assert.Equal(forwardJson, againJson);
        Assert.Equal(forwardMarkdown, againMarkdown);

        // The run summaries follow the order the runs came in; the selection (survivors and counts) does not.
        using JsonDocument forward = JsonDocument.Parse(forwardJson);
        using JsonDocument reversed = JsonDocument.Parse(reversedJson);
        Assert.Equal(
            forward.RootElement.GetProperty("survivors").GetRawText(),
            reversed.RootElement.GetProperty("survivors").GetRawText());
        Assert.Equal(
            forward.RootElement.GetProperty("counts").GetRawText(),
            reversed.RootElement.GetProperty("counts").GetRawText());
        Assert.Contains("| 1 | src/Lib/Calc.cs:7 | Arithmetic mutation | `x + 1` | `x - 1` | 3 | 2 |", forwardMarkdown, StringComparison.Ordinal);
        Assert.Contains("| 4 | src/Lib/Util.cs:6 | Equality mutation | `x == y` | `x != y` | 1 | 1 |", reversedMarkdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_output_json_carries_the_selection_the_counts_and_the_run_scores()
    {
        (byte[] json, _) = Output(2, Small(), Medium());

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal(MutationFixtures.Head, root.GetProperty("head").GetString());
        Assert.Equal(BaseRef, root.GetProperty("baseRef").GetString());
        JsonElement survivors = root.GetProperty("survivors");
        Assert.Equal(2, survivors.GetArrayLength());
        Assert.Equal(
            ["CalcFlowTests.Everything", "CalcTests.Hard_big"],
            [.. survivors[0].GetProperty("coveringTests").EnumerateArray().Select(static e => e.GetString())]);
        Assert.Equal("x + 1", survivors[0].GetProperty("originalText").GetString());
        Assert.Equal(3, survivors[0].GetProperty("methodComplexity").GetInt32());
        JsonElement counts = root.GetProperty("counts");
        Assert.Equal(5, counts.GetProperty("survivedMutants").GetInt32());
        Assert.Equal(4, counts.GetProperty("survivedLines").GetInt32());
        Assert.Equal(2, counts.GetProperty("droppedByCap").GetInt32());
        Assert.Equal(1, counts.GetProperty("noFastTest").GetInt32());

        // Small: 1 killed, 5 survived, 3 uncovered of 9 (the Block mutant is the one kill); medium: 4 killed.
        JsonElement runs = root.GetProperty("runs");
        Assert.Equal(["small", "medium"], [.. runs.EnumerateArray().Select(static r => r.GetProperty("tier").GetString())]);
        Assert.Equal(9, runs[0].GetProperty("mutants").GetInt32());
        Assert.Equal(9, runs[0].GetProperty("tested").GetInt32());
        Assert.Equal(1, runs[0].GetProperty("killed").GetInt32());
        Assert.Equal(5, runs[0].GetProperty("survived").GetInt32());
        Assert.Equal(3, runs[0].GetProperty("noCoverage").GetInt32());
        Assert.Equal(1.0 / 9.0, runs[0].GetProperty("score").GetDouble(), 10);
        Assert.Equal(9, runs[1].GetProperty("tested").GetInt32());
        Assert.Equal(3, runs[1].GetProperty("killed").GetInt32());
        Assert.Equal(4, runs[1].GetProperty("survived").GetInt32());
        Assert.Equal(2, runs[1].GetProperty("noCoverage").GetInt32());
    }

    // Under --affected the selection keeps only mutants on changed lines (#257), so a survivor the report holds outside them
    // (Stryker ignoring the ranges) is neither listed nor counted. Here only Calc lines 7-8 count as changed: the
    // Calc:12 and Util:6 survivors and the Util:5 no-coverage mutant are out of range.
    [Fact]
    public void An_out_of_range_survivor_is_neither_listed_nor_counted_under_affected_scope()
    {
        ChangedLines onlyCalcHard = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["src/Lib/Calc.cs"] = new(WholeFile: false, [new ChangedLineRange(7, 8)]),
        }, NoRepositoryRoot.Value);

        SurvivorSelection selection = SurvivorSelector.Select(
            MutationSelectionStep.FilterToChangedLines([Small(), Medium()], onlyCalcHard),
            static (file, line) => ComplexityAt(file, line),
            10);

        Assert.Equal(
            [("src/Lib/Calc.cs", 7), ("src/Lib/Calc.cs", 8)],
            [.. selection.Survivors.Select(static s => (s.File, s.StartLine))]);
        Assert.Equal(3, selection.SurvivedMutants);
        Assert.Equal(2, selection.SurvivedLines);
        Assert.Equal(0, selection.DroppedByCap);
        Assert.Equal(0, selection.NoFastTest);
    }

    // Under --full there are no changed lines: everything the reports hold stays in scope.
    [Fact]
    public void The_same_survivors_are_listed_under_full_scope()
    {
        SurvivorSelection selection = SurvivorSelector.Select(
            MutationSelectionStep.FilterToChangedLines([Small(), Medium()], changedLines: null),
            static (file, line) => ComplexityAt(file, line),
            10);

        Assert.Equal(
            [("src/Lib/Calc.cs", 7), ("src/Lib/Calc.cs", 8), ("src/Lib/Calc.cs", 12), ("src/Lib/Util.cs", 6)],
            [.. selection.Survivors.Select(static s => (s.File, s.StartLine))]);
        Assert.Equal(5, selection.SurvivedMutants);
        Assert.Equal(1, selection.NoFastTest);
    }
}
