using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class MutateMarkdownReportTests
{
    private static readonly SurvivorCounts _counts = new(SurvivedMutants: 5, SurvivedLines: 2, DroppedByCap: 1, NoFastTest: 3);

    private static readonly MutationRunSummary[] _runs =
        [new("tests/T.csproj", "src/A/A.csproj", "small", 42, Killed: 20, Survived: 10, NoCoverage: 5, Timeout: 5, Score: 25.0 / 30.0)];

    private static SelectedSurvivor Survivor(string original = "a + b", string replacement = "a - b") =>
        new("src/A.cs", 10, 5, 10, 10, "Arithmetic", original, replacement, ["T.One", "T.Two"], 7);

    private static string Render(
        string? baseSha = MutationFixtures.Base,
        string? baseRef = "origin/master",
        IReadOnlyList<SelectedSurvivor>? survivors = null,
        IReadOnlyList<MutationRunSummary>? runs = null,
        IReadOnlyList<MutationModuleScore>? modules = null,
        IReadOnlyList<string>? notes = null,
        IReadOnlyList<string>? skippedLarge = null)
    {
        return MutateMarkdownReport.Render(
            MutationFixtures.Head,
            baseSha,
            baseRef,
            survivors ?? [Survivor()],
            _counts,
            runs ?? _runs,
            modules ?? [],
            notes ?? [],
            skippedLarge ?? []);
    }

    private const string Hostile = "\n- FORGED\u001b\u202eb";

    private static void AssertNoForgedLine(string[] lines)
        => Assert.DoesNotContain(lines, line => line.StartsWith("- FORGED", StringComparison.Ordinal));

    private static string[] Lines(string report) => report.Split('\n', StringSplitOptions.TrimEntries);

    [Fact]
    public void The_report_starts_with_the_heading()
        => Assert.Equal("## Mutation testing (report only)", Lines(Render())[0]);

    [Fact]
    public void The_head_and_base_line_shows_the_first_twelve_characters_of_each_sha()
        => Assert.Equal("Head 0123456789ab, base origin/master (fedcba987654).", Lines(Render())[1]);

    [Fact]
    public void A_null_base_gives_the_no_base_line()
        => Assert.Equal("Head 0123456789ab, no base.", Lines(Render(baseSha: null, baseRef: null))[1]);

    [Fact]
    public void The_counts_line_lists_every_counter()
    {
        const string expected = "Survivors listed: 1. Survived mutants: 5 on 2 lines; dropped by the cap: 1; no fast test reaches: 3.";

        Assert.Equal(expected, Lines(Render())[2]);
    }

    [Fact]
    public void No_survivors_gives_the_no_survivors_line_and_no_table()
    {
        string report = Render(survivors: []);

        Assert.Contains("### Survivors\nNo survivors.", report.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("| # |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_survivor_is_a_table_row_with_location_code_cells_complexity_and_test_count()
    {
        string report = Render();

        Assert.Contains("| # | Location | Mutator | Original | Replacement | CC | Covering tests |", report, StringComparison.Ordinal);
        Assert.Contains("| 1 | src/A.cs:10 | Arithmetic | `a + b` | `a - b` | 7 | 2 |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Survivors_are_numbered_from_one()
    {
        string report = Render(survivors: [Survivor(), Survivor()]);

        Assert.Contains("| 2 | src/A.cs:10 |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Newlines_and_tabs_in_a_code_cell_become_a_space()
    {
        string report = Render(survivors: [Survivor(original: "a\nb\tc", replacement: "d\ne")]);

        Assert.Contains("| `a b c` | `d e` |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_carriage_return_line_feed_in_a_code_cell_becomes_one_space()
    {
        string report = Render(survivors: [Survivor(original: "a\r\nb")]);

        Assert.Contains("| `a b` |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pipe_in_a_code_cell_is_escaped()
    {
        string report = Render(survivors: [Survivor(original: "a | b")]);

        Assert.Contains(@"| `a \| b` |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_backtick_in_a_code_cell_switches_to_a_double_backtick_span()
    {
        string report = Render(survivors: [Survivor(original: "a`b")]);

        Assert.Contains("| `` a`b `` |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_replacement_is_shown_as_empty_without_backticks()
    {
        string report = Render(survivors: [Survivor(replacement: string.Empty)]);

        Assert.Contains("| `a + b` | (empty) | 7 |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_is_a_table_row_with_the_score_as_a_percentage()
    {
        string report = Render();

        Assert.Contains("| Test project | Production project | Tier | Mutants | Tested | Killed | Survived | No coverage | Timeout | Score |", report, StringComparison.Ordinal);
        Assert.Contains("| tests/T.csproj | src/A/A.csproj | small | 42 | 40 | 20 | 10 | 5 | 5 | 83.3% |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Tested_excludes_the_ignored_mutants_while_mutants_counts_them()
    {
        MutationRunSummary[] runs = [new("t", "p", "small", Mutants: 16, Killed: 5, Survived: 2, NoCoverage: 1, Timeout: 0, Score: 5.0 / 8.0)];

        string report = Render(runs: runs);

        Assert.Contains("| t | p | small | 16 | 8 | 5 | 2 | 1 | 0 | 62.5% |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_score_is_shown_as_not_available()
    {
        MutationRunSummary[] runs = [new("t", "p", "small", Mutants: 0, Killed: 0, Survived: 0, NoCoverage: 0, Timeout: 0, Score: null)];

        string report = Render(runs: runs);

        Assert.Contains("| t | p | small | 0 | 0 | 0 | 0 | 0 | 0 | n/a |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Modules_are_listed_when_there_are_any()
    {
        string report = Render(modules: [new MutationModuleScore("Core", Score: 0.5, Mutants: 4), new MutationModuleScore("Web", Score: null, Mutants: 0)]);

        Assert.Contains("### Modules", report, StringComparison.Ordinal);
        Assert.Contains("| Module | Mutants | Score |", report, StringComparison.Ordinal);
        Assert.Contains("| Core | 4 | 50.0% |", report, StringComparison.Ordinal);
        Assert.Contains("| Web | 0 | n/a |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Notes_are_listed_when_there_are_any()
    {
        string report = Render(notes: ["first note", "second note"]);

        Assert.Contains("### Notes", report, StringComparison.Ordinal);
        Assert.Contains("- first note", report, StringComparison.Ordinal);
        Assert.Contains("- second note", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Skipped_large_projects_are_listed_when_there_are_any()
    {
        string report = Render(skippedLarge: ["tests/Large.csproj"]);

        Assert.Contains("### Skipped large test projects", report, StringComparison.Ordinal);
        Assert.Contains("- tests/Large.csproj", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_modules_notes_and_skipped_sections_are_left_out()
    {
        string report = Render();

        Assert.DoesNotContain("### Modules", report, StringComparison.Ordinal);
        Assert.DoesNotContain("### Notes", report, StringComparison.Ordinal);
        Assert.DoesNotContain("### Skipped large test projects", report, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_input_gives_the_same_report()
        => Assert.Equal(Render(), Render());

    [Fact]
    public void Null_arguments_throw()
    {
        const string head = MutationFixtures.Head;

        _ = Assert.Throws<ArgumentNullException>(() => MutateMarkdownReport.Render(head: null!, baseSha: null, baseRef: null, [], _counts, [], [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateMarkdownReport.Render(head, baseSha: null, baseRef: null, survivors: null!, _counts, [], [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateMarkdownReport.Render(head, baseSha: null, baseRef: null, [], counts: null!, [], [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateMarkdownReport.Render(head, baseSha: null, baseRef: null, [], _counts, runs: null!, [], [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateMarkdownReport.Render(head, baseSha: null, baseRef: null, [], _counts, [], modules: null!, [], []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateMarkdownReport.Render(head, baseSha: null, baseRef: null, [], _counts, [], [], notes: null!, []));
        _ = Assert.Throws<ArgumentNullException>(() => MutateMarkdownReport.Render(head, baseSha: null, baseRef: null, [], _counts, [], [], [], skippedLarge: null!));
    }

    [Fact]
    public void A_survivor_with_hostile_text_in_every_cell_stays_on_its_own_row_cleaned()
    {
        SelectedSurvivor survivor = new("src/A" + Hostile + ".cs", 10, 5, 10, 10, "Mut" + Hostile, "a" + Hostile, "b" + Hostile, ["T.One"], 7);

        string[] lines = Lines(Render(survivors: [survivor]));

        Assert.Contains("| 1 | src/A - FORGED??b.cs:10 | Mut - FORGED??b | `a - FORGED??b` | `b - FORGED??b` | 7 | 1 |", lines, StringComparer.Ordinal);
        AssertNoForgedLine(lines);
    }

    [Fact]
    public void A_run_and_a_module_with_hostile_text_stay_on_their_own_rows_cleaned()
    {
        MutationRunSummary[] runs = [new("t" + Hostile, "p" + Hostile, "x" + Hostile, 1, Killed: 1, Survived: 0, NoCoverage: 0, Timeout: 0, Score: 1.0)];

        string[] lines = Lines(Render(runs: runs, modules: [new MutationModuleScore("m" + Hostile, Score: 0.5, Mutants: 4)]));

        Assert.Contains("| t - FORGED??b | p - FORGED??b | x - FORGED??b | 1 | 1 | 1 | 0 | 0 | 0 | 100.0% |", lines, StringComparer.Ordinal);
        Assert.Contains("| m - FORGED??b | 4 | 50.0% |", lines, StringComparer.Ordinal);
        AssertNoForgedLine(lines);
    }

    [Fact]
    public void The_base_ref_with_hostile_text_stays_on_the_head_line_cleaned()
    {
        string[] lines = Lines(Render(baseRef: "r" + Hostile));

        Assert.Equal("Head 0123456789ab, base r?- FORGED??b (fedcba987654).", lines[1]);
        AssertNoForgedLine(lines);
    }

    [Fact]
    public void A_skipped_large_name_with_hostile_text_continues_on_an_indented_cleaned_line()
    {
        string report = Render(skippedLarge: ["s" + Hostile]).ReplaceLineEndings("\n");

        Assert.Contains("\n### Skipped large test projects\n- s\n    \\- FORGED??b\n", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_multi_line_note_with_hostile_text_continues_on_an_indented_cleaned_line()
    {
        string[] lines = Render(notes: ["n" + Hostile]).ReplaceLineEndings("\n").Split('\n');

        int at = Array.IndexOf(lines, "- n");
        Assert.True(at >= 0);
        Assert.Equal("    \\- FORGED??b", lines[at + 1]);
        Assert.DoesNotContain(lines, line => line.StartsWith("- FORGED", StringComparison.Ordinal));
    }
}
