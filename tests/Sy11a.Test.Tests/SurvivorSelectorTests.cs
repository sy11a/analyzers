using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class SurvivorSelectorTests
{
    private static MutantResult Mutant(
        string status,
        string file = "src/A.cs",
        int line = 10,
        int column = 5,
        string mutator = "Arithmetic",
        string replacement = "a - b",
        string original = "a + b",
        params string[] tests) =>
        new(file, line, column, line, column + 5, status, mutator, original, replacement, tests);

    private static MutationRunResult Run(params MutantResult[] mutants) =>
        new("tests/A.Tests/A.Tests.csproj", "src/A/A.csproj", "small", mutants);

    private static readonly Func<string, int, int> _zero = static (_, _) => 0;

    private static SurvivorSelection Select(int cap, params MutationRunResult[] runs) =>
        SurvivorSelector.Select(runs, _zero, cap);

    [Fact]
    public void Only_survived_mutants_are_listed()
    {
        SurvivorSelection result = Select(
            10,
            Run(
                Mutant("Survived", line: 1),
                Mutant("Killed", line: 2),
                Mutant("Timeout", line: 3),
                Mutant("NoCoverage", line: 4),
                Mutant("CompileError", line: 5)));

        SelectedSurvivor only = Assert.Single(result.Survivors);
        Assert.Equal(1, only.StartLine);
        Assert.Equal(1, result.SurvivedMutants);
        Assert.Equal(1, result.SurvivedLines);
        Assert.Equal(0, result.DroppedByCap);
    }

    [Fact]
    public void One_survivor_per_line_the_first_in_mutator_order()
    {
        SurvivorSelection result = Select(
            10,
            Run(
                Mutant("Survived", mutator: "Logical", replacement: "x"),
                Mutant("Survived", mutator: "Arithmetic", replacement: "y"),
                Mutant("Survived", mutator: "Equality", replacement: "z")));

        SelectedSurvivor only = Assert.Single(result.Survivors);
        Assert.Equal("Arithmetic", only.Mutator);
        Assert.Equal(3, result.SurvivedMutants);
        Assert.Equal(1, result.SurvivedLines);
    }

    [Fact]
    public void Same_line_and_mutator_tie_breaks_on_column_then_end_then_replacement()
    {
        SurvivorSelection byColumn = Select(
            10,
            Run(
                Mutant("Survived", column: 9, replacement: "a"),
                Mutant("Survived", column: 3, replacement: "b")));
        Assert.Equal(3, Assert.Single(byColumn.Survivors).StartColumn);

        SurvivorSelection byEndLine = Select(
            10,
            Run(
                new MutantResult("src/A.cs", 10, 5, 12, 1, "Survived", "M", "o", "r", []),
                new MutantResult("src/A.cs", 10, 5, 11, 9, "Survived", "M", "o", "r", [])));
        Assert.Equal(11, Assert.Single(byEndLine.Survivors).EndLine);

        SurvivorSelection byEndColumn = Select(
            10,
            Run(
                new MutantResult("src/A.cs", 10, 5, 10, 20, "Survived", "M", "o", "r", []),
                new MutantResult("src/A.cs", 10, 5, 10, 8, "Survived", "M", "o", "r", [])));
        Assert.Equal(8, Assert.Single(byEndColumn.Survivors).EndColumn);

        SurvivorSelection byReplacement = Select(
            10,
            Run(
                new MutantResult("src/A.cs", 10, 5, 10, 8, "Survived", "M", "o", "zz", []),
                new MutantResult("src/A.cs", 10, 5, 10, 8, "Survived", "M", "o", "aa", [])));
        Assert.Equal("aa", Assert.Single(byReplacement.Survivors).Replacement);
    }

    [Fact]
    public void Ranked_by_complexity_descending_then_file_then_line()
    {
        Dictionary<(string, int), int> complexity = new()
        {
            [("src/B.cs", 1)] = 5,
            [("src/A.cs", 9)] = 5,
            [("src/A.cs", 2)] = 5,
            [("src/C.cs", 1)] = 9,
            [("src/A.cs", 20)] = 1,
        };
        MutationRunResult run = Run(
            Mutant("Survived", file: "src/B.cs", line: 1),
            Mutant("Survived", file: "src/A.cs", line: 9),
            Mutant("Survived", file: "src/A.cs", line: 2),
            Mutant("Survived", file: "src/C.cs", line: 1),
            Mutant("Survived", file: "src/A.cs", line: 20));

        SurvivorSelection result = SurvivorSelector.Select([run], (f, l) => complexity[(f, l)], 10);

        Assert.Equal(
            [("src/C.cs", 1, 9), ("src/A.cs", 2, 5), ("src/A.cs", 9, 5), ("src/B.cs", 1, 5), ("src/A.cs", 20, 1)],
            [.. result.Survivors.Select(static s => (s.File, s.StartLine, s.MethodComplexity))]);
    }

    [Fact]
    public void Cap_keeps_the_top_rows_and_counts_the_dropped_lines()
    {
        MutationRunResult run = Run(
            Mutant("Survived", line: 1),
            Mutant("Survived", line: 2),
            Mutant("Survived", line: 3),
            Mutant("Survived", line: 3, mutator: "Other"));

        SurvivorSelection result = Select(2, run);

        Assert.Equal([1, 2], [.. result.Survivors.Select(static s => s.StartLine)]);
        Assert.Equal(4, result.SurvivedMutants);
        Assert.Equal(3, result.SurvivedLines);
        Assert.Equal(1, result.DroppedByCap);
    }

    [Fact]
    public void Cap_of_zero_drops_everything()
    {
        SurvivorSelection result = Select(0, Run(Mutant("Survived", line: 1), Mutant("Survived", line: 2)));

        Assert.Empty(result.Survivors);
        Assert.Equal(2, result.DroppedByCap);
        Assert.Equal(2, result.SurvivedLines);
    }

    [Fact]
    public void Negative_cap_and_null_arguments_throw()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => SurvivorSelector.Select([], _zero, -1));
        _ = Assert.Throws<ArgumentNullException>(() => SurvivorSelector.Select(null!, _zero, 1));
        _ = Assert.Throws<ArgumentNullException>(() => SurvivorSelector.Select([], null!, 1));
    }

    [Fact]
    public void Killed_in_one_run_and_survived_in_another_is_not_a_survivor()
    {
        SurvivorSelection result = Select(
            10,
            Run(Mutant("Survived", tests: "T1")),
            Run(Mutant("Killed")));

        Assert.Empty(result.Survivors);
        Assert.Equal(0, result.SurvivedMutants);
        Assert.Equal(0, result.NoFastTest);
    }

    [Fact]
    public void Timeout_in_one_run_also_detects_the_mutant()
    {
        SurvivorSelection result = Select(10, Run(Mutant("Survived")), Run(Mutant("Timeout")));

        Assert.Empty(result.Survivors);
    }

    [Fact]
    public void Covering_tests_come_from_surviving_runs_only_distinct_and_sorted()
    {
        SurvivorSelection result = Select(
            10,
            Run(Mutant("Survived", tests: ["b", "a"])),
            Run(Mutant("NoCoverage", tests: ["ignored"])),
            Run(Mutant("Survived", tests: ["c", "a"])));

        SelectedSurvivor only = Assert.Single(result.Survivors);
        Assert.Equal(["a", "b", "c"], only.CoveringTests);
    }

    [Fact]
    public void Original_text_is_taken_from_the_first_run()
    {
        SurvivorSelection result = Select(
            10,
            Run(Mutant("NoCoverage", original: "first")),
            Run(Mutant("Survived", original: "second")));

        Assert.Equal("first", Assert.Single(result.Survivors).OriginalText);
    }

    [Fact]
    public void No_fast_test_counts_mutants_uncovered_in_every_run_they_appear_in()
    {
        SurvivorSelection result = Select(
            10,
            Run(
                Mutant("NoCoverage", line: 1),
                Mutant("NoCoverage", line: 2),
                Mutant("NoCoverage", line: 3)),
            Run(
                Mutant("NoCoverage", line: 1),
                Mutant("Survived", line: 2),
                Mutant("Killed", line: 3)));

        Assert.Equal(1, result.NoFastTest);
        Assert.Equal(2, Assert.Single(result.Survivors).StartLine);
    }

    [Fact]
    public void Ignored_statuses_take_no_part()
    {
        SurvivorSelection result = Select(
            10,
            Run(
                Mutant("CompileError", line: 1),
                Mutant("RuntimeError", line: 2),
                Mutant("Ignored", line: 3),
                Mutant("Pending", line: 4),
                Mutant("NoCoverage", line: 5)),
            Run(
                Mutant("Survived", line: 1),
                Mutant("NoCoverage", line: 3),
                Mutant("Ignored", line: 5)));

        Assert.Equal([1], [.. result.Survivors.Select(static s => s.StartLine)]);
        Assert.Equal(2, result.NoFastTest);
    }

    [Fact]
    public void Ignored_status_does_not_detect_a_survivor()
    {
        SurvivorSelection result = Select(10, Run(Mutant("Survived")), Run(Mutant("CompileError")));

        _ = Assert.Single(result.Survivors);
    }

    [Fact]
    public void The_same_runs_in_another_order_give_the_same_result()
    {
        MutationRunResult first = Run(
            Mutant("Survived", line: 1, tests: ["z", "y"]),
            Mutant("NoCoverage", line: 2),
            Mutant("Survived", line: 3, tests: "t"));
        MutationRunResult second = Run(
            Mutant("Survived", line: 1, tests: ["x"]),
            Mutant("NoCoverage", line: 2),
            Mutant("Killed", line: 3));

        SurvivorSelection forward = Select(10, first, second);
        SurvivorSelection backward = Select(10, second, first);

        Assert.Equal(forward.Survivors, backward.Survivors, static (l, r) => EqualRows(l, r));
        Assert.Equal(forward.SurvivedMutants, backward.SurvivedMutants);
        Assert.Equal(forward.SurvivedLines, backward.SurvivedLines);
        Assert.Equal(forward.DroppedByCap, backward.DroppedByCap);
        Assert.Equal(forward.NoFastTest, backward.NoFastTest);
        Assert.Equal(["x", "y", "z"], forward.Survivors[0].CoveringTests);
    }

    private static bool EqualRows(SelectedSurvivor left, SelectedSurvivor right)
    {
        return string.Equals(left.File, right.File, StringComparison.Ordinal)
            && left.StartLine == right.StartLine
            && string.Equals(left.Mutator, right.Mutator, StringComparison.Ordinal)
            && string.Equals(left.Replacement, right.Replacement, StringComparison.Ordinal)
            && left.MethodComplexity == right.MethodComplexity
            && left.CoveringTests.SequenceEqual(right.CoveringTests, StringComparer.Ordinal);
    }
}
