using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #246: `MutateCommand.NotesOf` and `MutateCommand.ExitCodeOf` turn the finished pair iteration into the notes the writer gets
// and the exit code of the run.
public sealed class FinishPairsTests
{
    private const string ProdY = "/repo/src/ProdY/ProdY.csproj";

    private static TestProject Test(string name)
    {
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        return new TestProject(name, $"/repo/src/{name}/{name}.csproj", $"src/{name}/{name}.csproj", "/x.dll", limit);
    }

    private static MutateCommand.PairIteration Iteration(bool interrupted, bool toolFailure, bool lostMidPair = false)
    {
        return new MutateCommand.PairIteration(
            [MutationFixtures.Run()],
            [],
            lostMidPair ? Test("A.Tests") : null,
            lostMidPair ? ProdY : null,
            lostMidPair,
            interrupted,
            toolFailure,
            FinishedPairs: 1);
    }

    // The two pieces the run composes after the iteration: the notes the writer gets and the exit code of the run.
    private static (int Exit, IReadOnlyList<string>? Notes) Finish(MutateCommand.PairIteration iteration, int writeExitCode)
        => (MutateCommand.ExitCodeOf(iteration, writeExitCode), MutateCommand.NotesOf(iteration, totalPairs: 3));

    // The signal cancelled the run's token; the finished pairs are still written, and the run exits 143.
    [Fact]
    public void Finish_InterruptedAndWritten_IsExit143_WithTheNote()
    {
        (int exit, IReadOnlyList<string>? notes) = Finish(Iteration(interrupted: true, toolFailure: false, lostMidPair: true), writeExitCode: 0);

        Assert.Equal(143, exit);
        Assert.Equal(
            ["interrupted: stopped by a signal after 1 of 3 pairs; the run of A.Tests x ProdY.csproj was lost"],
            notes,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Finish_InterruptedBetweenPairs_WritesTheNoteWithoutALostClause()
    {
        (int exit, IReadOnlyList<string>? notes) = Finish(Iteration(interrupted: true, toolFailure: false), writeExitCode: 0);

        Assert.Equal(143, exit);
        Assert.Equal(["interrupted: stopped by a signal after 1 of 3 pairs"], notes, StringComparer.Ordinal);
    }

    [Fact]
    public void Finish_InterruptedAndTheWriteFails_IsExitTwo()
    {
        (int exit, _) = Finish(Iteration(interrupted: true, toolFailure: false, lostMidPair: true), writeExitCode: 2);

        Assert.Equal(2, exit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Finish_NotInterrupted_PassesTheWriteResultThrough_WithoutNotes(int writeExitCode)
    {
        (int exit, IReadOnlyList<string>? notes) = Finish(Iteration(interrupted: false, toolFailure: false), writeExitCode);

        Assert.Equal(writeExitCode, exit);
        Assert.Null(notes);
    }

    [Fact]
    public void Finish_ASpentBudget_GivesABudgetNote_AndExitsZero()
    {
        MutateCommand.PairIteration spent = Iteration(interrupted: false, toolFailure: false) with { SkippedForBudget = ["A.Tests x ProdY.csproj", "B.Tests x ProdX.csproj"] };

        (int exit, IReadOnlyList<string>? notes) = Finish(spent, writeExitCode: 0);

        Assert.Equal(0, exit);
        Assert.Equal(["time budget spent: 2 of 3 pairs were skipped after 1 finished: A.Tests x ProdY.csproj, B.Tests x ProdX.csproj"], notes);
    }

    [Fact]
    public void Finish_AnOverrun_GivesTheOverrunNote_AndExitsZero()
    {
        MutateCommand.PairIteration overrun = Iteration(interrupted: false, toolFailure: false) with { OverrunForBudget = "A.Tests x ProdY.csproj" };

        (int exit, IReadOnlyList<string>? notes) = Finish(overrun, writeExitCode: 0);

        Assert.Equal(0, exit);
        Assert.Equal(["time budget overrun: the run of A.Tests x ProdY.csproj finished after the session budget expired"], notes);
    }

    [Fact]
    public void Finish_ASpentBudgetAndAnOverrun_GivesTheBudgetNoteThenTheOverrunNote()
    {
        MutateCommand.PairIteration both = Iteration(interrupted: false, toolFailure: false) with
        {
            SkippedForBudget = ["B.Tests x ProdX.csproj"],
            OverrunForBudget = "A.Tests x ProdY.csproj",
        };

        (_, IReadOnlyList<string>? notes) = Finish(both, writeExitCode: 0);

        Assert.Equal(2, notes!.Count);
        Assert.StartsWith("time budget spent:", notes[0], StringComparison.Ordinal);
        Assert.StartsWith("time budget overrun:", notes[1], StringComparison.Ordinal);
    }
}
