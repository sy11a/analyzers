using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class MutationRunCountsTests
{
    private static MutantResult Mutant(string status) => MutationFixtures.Mutant("src/A.cs", 1, status);

    [Fact]
    public void Each_status_is_counted_in_its_own_bucket()
    {
        MutationRunCounts.StatusCounts counts = MutationRunCounts.ByStatus(
        [
            Mutant("Killed"), Mutant("Killed"), Mutant("Killed"),
            Mutant("Survived"), Mutant("Survived"),
            Mutant("NoCoverage"),
            Mutant("Timeout"), Mutant("Timeout"), Mutant("Timeout"), Mutant("Timeout"),
        ]);

        Assert.Equal(new MutationRunCounts.StatusCounts(Killed: 3, Survived: 2, NoCoverage: 1, Timeout: 4), counts);
    }

    [Fact]
    public void Other_statuses_count_in_nothing()
    {
        MutationRunCounts.StatusCounts counts = MutationRunCounts.ByStatus([Mutant("Ignored"), Mutant("CompileError"), Mutant("Pending")]);

        Assert.Equal(new MutationRunCounts.StatusCounts(0, 0, 0, 0), counts);
    }

    [Fact]
    public void Status_comparison_is_ordinal()
    {
        MutationRunCounts.StatusCounts counts = MutationRunCounts.ByStatus([Mutant("killed"), Mutant("SURVIVED")]);

        Assert.Equal(new MutationRunCounts.StatusCounts(0, 0, 0, 0), counts);
    }

    [Fact]
    public void No_mutants_count_as_zero()
        => Assert.Equal(new MutationRunCounts.StatusCounts(0, 0, 0, 0), MutationRunCounts.ByStatus([]));

    [Fact]
    public void A_null_mutant_list_throws()
        => _ = Assert.Throws<ArgumentNullException>(() => MutationRunCounts.ByStatus(null!));

    [Fact]
    public void Score_is_killed_plus_timeout_over_all_four_counts()
        => Assert.Equal(0.5, MutationRunCounts.Score(killed: 1, timeout: 1, survived: 1, noCoverage: 1));

    [Fact]
    public void Score_is_one_when_nothing_survived()
        => Assert.Equal(1.0, MutationRunCounts.Score(killed: 3, timeout: 0, survived: 0, noCoverage: 0));

    [Fact]
    public void Score_is_zero_when_nothing_was_killed()
        => Assert.Equal(0.0, MutationRunCounts.Score(killed: 0, timeout: 0, survived: 2, noCoverage: 1));

    [Fact]
    public void Score_is_null_when_the_denominator_is_zero()
        => Assert.Null(MutationRunCounts.Score(0, 0, 0, 0));
}
