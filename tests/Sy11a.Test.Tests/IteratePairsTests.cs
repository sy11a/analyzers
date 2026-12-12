using Sy11a.Test.Cli;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

// #246: the shared pair iteration of `mutate` stops on a signal (our token cancelled) and records how far it got.
public sealed class IteratePairsTests : IDisposable
{
    private const string ProdX = "/repo/src/ProdX/ProdX.csproj";
    private const string ProdY = "/repo/src/ProdY/ProdY.csproj";

    // The affected plan's delegate never reads the repository root or the temp root; they are the full plan's.
    private const string RepositoryRoot = "/repo";
    private const string TempRoot = "/repo/tmp";

    private static readonly MutateCommand.StrykerInstall _install = new("/stryker/dotnet-stryker", "/stryker");

    private static readonly TestProject _testA = Test("A.Tests");
    private static readonly TestProject _testB = Test("B.Tests");

    private static readonly List<(TestProject Test, string ProductionPath)> _threePairs = [(_testA, ProdX), (_testA, ProdY), (_testB, ProdX)];

    private readonly CancellationTokenSource _signal = new();

    private readonly List<(string Test, string Production)> _calls = [];

    private readonly ManualTimeProvider _clock = new();

    public void Dispose() => _signal.Dispose();

    private static TestProject Test(string name)
    {
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        return new TestProject(name, $"/repo/src/{name}/{name}.csproj", $"src/{name}/{name}.csproj", "/x.dll", limit);
    }

    // What the fake per-pair callback does for one pair: optionally raise our signal first, then answer.
    private enum Answer
    {
        Run,
        NoWork,
        ToolFailure,
        CanceledOnOurToken,
        CanceledElsewhere,
    }

    private readonly record struct Step(bool Signal, Answer Answer)
    {
        public static Step Of(Answer answer) => new(Signal: false, answer);

        public static Step AfterSignal(Answer answer) => new(Signal: true, answer);
    }

    // The callback records every invocation and answers pair N with step N; a pair past the last step fails the test.
    private Func<TestProject, string, MutateCommand.StrykerInstall, CancellationToken, Task<MutateCommand.PairOutcome?>> Callback(params Step[] steps)
    {
        return async (test, production, install, token) =>
        {
            Assert.Same(_install, install);
            _calls.Add((test.Name, production));
            Assert.True(_calls.Count <= steps.Length, $"pair {_calls.Count} was not expected to run");
            Step step = steps[_calls.Count - 1];
            if (step.Signal)
            {
                await _signal.CancelAsync();
            }

            return step.Answer switch
            {
                Answer.Run => MutateCommand.PairOutcome.Run(MutationFixtures.Run(MutationFixtures.Mutant("src/Prod/A.cs", 1, "Killed"))),
                Answer.NoWork => null,
                Answer.ToolFailure => MutateCommand.PairOutcome.ToolFailure(),
                Answer.CanceledOnOurToken => throw new OperationCanceledException(token),
                _ => throw new OperationCanceledException(),
            };
        };
    }

    // The plan of the affected session: each pair answers the next of the given steps.
    private MutateCommand.PairRunPlan Plan(params Step[] steps) => MutateCommand.PairRunPlan.Affected(Callback(steps));

    [Fact]
    public async Task IteratePairs_EveryPairRuns_FinishesAllPairsWithoutInterruptionAsync()
    {
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, Plan(Step.Of(Answer.Run), Step.Of(Answer.Run), Step.Of(Answer.Run)), RepositoryRoot, TempRoot, _clock, timeBudget: null, budgetStarted: null, _signal.Token);

        Assert.False(iteration.Interrupted);
        Assert.False(iteration.ToolFailure);
        Assert.False(iteration.LostMidPair);
        Assert.Equal(3, iteration.FinishedPairs);
        Assert.Equal(3, iteration.Runs.Count);
        Assert.Equal(3, iteration.Summaries.Count);
        Assert.Equal([("A.Tests", ProdX), ("A.Tests", ProdY), ("B.Tests", ProdX)], _calls);
    }

    // #1541: the affected plan's delegate resolves the LangVersion per pair itself (BuildAffectedPairDelegate); the shared
    // iteration's `langVersionOf` belongs to the full plan's direct Stryker call and is never asked for an affected pair.
    [Fact]
    public async Task IteratePairs_AffectedPlan_NeverAsksLangVersionOfAsync()
    {
        List<string> asked = [];

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs,
            _install,
            Plan(Step.Of(Answer.Run), Step.Of(Answer.Run), Step.Of(Answer.Run)),
            RepositoryRoot,
            TempRoot,
            _clock,
            timeBudget: null,
            budgetStarted: null,
            _signal.Token,
            langVersionOf: production =>
            {
                asked.Add(production);
                return "latest";
            });

        Assert.Equal(3, iteration.FinishedPairs);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task IteratePairs_CanceledExceptionWithOurTokenCancelled_AfterOneFinishedPair_RecordsTheLostPairAsync()
    {
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs,
            _install,
            Plan(
                Step.Of(Answer.Run),
                Step.AfterSignal(Answer.CanceledOnOurToken)),
            RepositoryRoot,
            TempRoot,
            _clock,
            timeBudget: null,
            budgetStarted: null,
            _signal.Token);

        Assert.True(iteration.Interrupted);
        Assert.False(iteration.ToolFailure);
        Assert.True(iteration.LostMidPair);
        Assert.Same(_testA, iteration.LostTestProject);
        Assert.Equal(ProdY, iteration.LostProductionPath);
        Assert.Equal(1, iteration.FinishedPairs);
        MutationRunResult run = Assert.Single(iteration.Runs);
        Assert.Equal("tests/T/T.csproj", run.TestProject);
        _ = Assert.Single(iteration.Summaries);
        Assert.Equal(2, _calls.Count);
    }

    // Stryker can die from the same signal and come back as a tool failure: the pair is lost, not a tool failure.
    [Fact]
    public async Task IteratePairs_ToolFailureWithOurTokenCancelled_IsAnInterruptionAsync()
    {
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs,
            _install,
            Plan(
                Step.Of(Answer.Run),
                Step.AfterSignal(Answer.ToolFailure)),
            RepositoryRoot,
            TempRoot,
            _clock,
            timeBudget: null,
            budgetStarted: null,
            _signal.Token);

        // The token was already cancelled when the outcome came back: no grace wait.
        Assert.Empty(_clock.DueTimes);
        Assert.True(iteration.Interrupted);
        Assert.False(iteration.ToolFailure);
        Assert.True(iteration.LostMidPair);
        Assert.Same(_testA, iteration.LostTestProject);
        Assert.Equal(ProdY, iteration.LostProductionPath);
        Assert.Equal(1, iteration.FinishedPairs);
        _ = Assert.Single(iteration.Runs);
    }

    // #246 grace: the tool failure comes back before the signal reaches our token; the 2 s wait lets it catch up.
    [Fact]
    public async Task IteratePairs_ToolFailureWithTheSignalArrivingWithinTheGrace_IsAnInterruptionAsync()
    {
        Task<MutateCommand.PairIteration> running = MutateCommand.IteratePairsAsync(
            _threePairs, _install, Plan(Step.Of(Answer.Run), Step.Of(Answer.ToolFailure)), RepositoryRoot, TempRoot, _clock, timeBudget: null, budgetStarted: null, _signal.Token);
        Assert.Equal([TimeSpan.FromSeconds(2)], _clock.DueTimes);
        Assert.False(running.IsCompleted);
        await _signal.CancelAsync();

        MutateCommand.PairIteration iteration = await running;

        Assert.True(iteration.Interrupted);
        Assert.False(iteration.ToolFailure);
        Assert.True(iteration.LostMidPair);
        Assert.Same(_testA, iteration.LostTestProject);
        Assert.Equal(ProdY, iteration.LostProductionPath);
        Assert.Equal(1, iteration.FinishedPairs);
        Assert.Equal(2, _calls.Count);
    }

    // No signal within the 2 s grace: a real tool failure.
    [Fact]
    public async Task IteratePairs_ToolFailureWithoutASignal_IsAToolFailureAndStopsAsync()
    {
        Task<MutateCommand.PairIteration> running = MutateCommand.IteratePairsAsync(
            _threePairs, _install, Plan(Step.Of(Answer.Run), Step.Of(Answer.ToolFailure)), RepositoryRoot, TempRoot, _clock, timeBudget: null, budgetStarted: null, _signal.Token);
        Assert.Equal([TimeSpan.FromSeconds(2)], _clock.DueTimes);
        Assert.False(running.IsCompleted);
        _clock.FireAll();

        MutateCommand.PairIteration iteration = await running;

        Assert.True(iteration.ToolFailure);
        Assert.False(iteration.Interrupted);
        Assert.False(iteration.LostMidPair);
        Assert.Null(iteration.LostTestProject);
        Assert.Null(iteration.LostProductionPath);
        Assert.Equal(2, _calls.Count);
    }

    // The signal lands after the first pair returned: nothing is lost and the second pair never starts.
    [Fact]
    public async Task IteratePairs_TokenCancelledBetweenPairs_StopsBeforeTheNextPairWithoutALostPairAsync()
    {
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, Plan(Step.AfterSignal(Answer.Run)), RepositoryRoot, TempRoot, _clock, timeBudget: null, budgetStarted: null, _signal.Token);

        Assert.True(iteration.Interrupted);
        Assert.False(iteration.ToolFailure);
        Assert.False(iteration.LostMidPair);
        Assert.Null(iteration.LostTestProject);
        Assert.Null(iteration.LostProductionPath);
        Assert.Equal(1, iteration.FinishedPairs);
        _ = Assert.Single(iteration.Runs);
        Assert.Equal([("A.Tests", ProdX)], _calls);
    }

    [Fact]
    public async Task IteratePairs_TokenCancelledBeforeTheFirstPair_RunsNothingAsync()
    {
        await _signal.CancelAsync();

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, Plan(), RepositoryRoot, TempRoot, _clock, timeBudget: null, budgetStarted: null, _signal.Token);

        Assert.True(iteration.Interrupted);
        Assert.False(iteration.LostMidPair);
        Assert.Equal(0, iteration.FinishedPairs);
        Assert.Empty(iteration.Runs);
        Assert.Empty(_calls);
    }

    // A Stryker-side cancellation on another token is not our signal.
    [Fact]
    public async Task IteratePairs_CanceledExceptionWithOurTokenNotCancelled_PropagatesAsync()
    {
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await MutateCommand.IteratePairsAsync(
                _threePairs, _install, Plan(Step.Of(Answer.Run), Step.Of(Answer.CanceledElsewhere)), RepositoryRoot, TempRoot, _clock, timeBudget: null, budgetStarted: null, _signal.Token));

        Assert.False(_signal.IsCancellationRequested);
        Assert.Equal(2, _calls.Count);
    }

    [Fact]
    public async Task IteratePairs_NullOutcomes_CountAsFinishedPairsButAddNoRunAsync()
    {
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs,
            _install,
            Plan(
                Step.Of(Answer.NoWork),
                Step.AfterSignal(Answer.NoWork)),
            RepositoryRoot,
            TempRoot,
            _clock,
            timeBudget: null,
            budgetStarted: null,
            _signal.Token);

        Assert.True(iteration.Interrupted);
        Assert.False(iteration.LostMidPair);
        Assert.Equal(2, iteration.FinishedPairs);
        Assert.Empty(iteration.Runs);
        Assert.Empty(iteration.Summaries);
    }

    [Fact]
    public async Task IteratePairs_NullOutcomeBeforeALostPair_CountsInFinishedPairsAsync()
    {
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs,
            _install,
            Plan(
                Step.Of(Answer.NoWork),
                Step.Of(Answer.Run),
                Step.AfterSignal(Answer.CanceledOnOurToken)),
            RepositoryRoot,
            TempRoot,
            _clock,
            timeBudget: null,
            budgetStarted: null,
            _signal.Token);

        Assert.True(iteration.LostMidPair);
        Assert.Same(_testB, iteration.LostTestProject);
        Assert.Equal(ProdX, iteration.LostProductionPath);
        Assert.Equal(2, iteration.FinishedPairs);
        _ = Assert.Single(iteration.Runs);
    }

    [Fact]
    public void BuildInterruptedNote_MidPair_NamesTheLostTestProjectAndProductionFile()
    {
        string note = MutateCommand.BuildInterruptedNote(1, 3, _testA, ProdY, lostMidPair: true);

        Assert.Equal("interrupted: stopped by a signal after 1 of 3 pairs; the run of A.Tests x ProdY.csproj was lost", note);
    }

    [Fact]
    public void BuildInterruptedNote_BetweenPairs_HasNoLostClause()
    {
        string note = MutateCommand.BuildInterruptedNote(2, 3, lostTestProject: null, lostProductionPath: null, lostMidPair: false);

        Assert.Equal("interrupted: stopped by a signal after 2 of 3 pairs", note);
    }

    [Fact]
    public void BuildInterruptedNote_NotMidPair_IgnoresAGivenLostPair()
    {
        string note = MutateCommand.BuildInterruptedNote(0, 1, _testA, ProdX, lostMidPair: false);

        Assert.Equal("interrupted: stopped by a signal after 0 of 1 pairs", note);
    }

    // A session time budget (`mutate --full --time-budget`): each pair "takes" ten minutes on a fake clock.
    private MutateCommand.PairRunPlan BudgetPlan(AutoAdvanceClock clock, Answer answer = Answer.Run)
    {
        return MutateCommand.PairRunPlan.Affected(async (test, production, _, _) =>
        {
            _calls.Add((test.Name, production));
            clock.Advance(TimeSpan.FromMinutes(10));
            await Task.Yield();
            return answer switch
            {
                Answer.ToolFailure => MutateCommand.PairOutcome.ToolFailure(),
                _ => MutateCommand.PairOutcome.Run(MutationFixtures.Run(MutationFixtures.Mutant("src/Prod/A.cs", 1, "Killed"))),
            };
        });
    }

    [Fact]
    public async Task IteratePairs_ASpentBudgetSkipsThePairsLeft_WithoutFailingOrInterruptingAsync()
    {
        AutoAdvanceClock clock = new();
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, TimeSpan.FromMinutes(15), budgetStarted: null, _signal.Token);

        // The budget is checked before each pair: 0 and 10 minutes are inside it, 20 is not.
        Assert.Equal([("A.Tests", ProdX), ("A.Tests", ProdY)], _calls);
        Assert.Equal(["B.Tests x ProdX.csproj"], iteration.SkippedForBudget);
        Assert.Equal(2, iteration.FinishedPairs);
        Assert.Equal(2, iteration.Runs.Count);
        Assert.False(iteration.Interrupted);
        Assert.False(iteration.ToolFailure);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(31)]
    public async Task IteratePairs_ABudgetThatIsNotSpentOrNoBudget_RunsEveryPairAsync(int? minutes)
    {
        TimeSpan? budget = minutes is int m ? TimeSpan.FromMinutes(m) : null;

        AutoAdvanceClock clock = new();
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, budget, budgetStarted: null, _signal.Token);

        Assert.Equal(3, _calls.Count);
        Assert.Null(iteration.SkippedForBudget);
        Assert.Equal(3, iteration.FinishedPairs);
    }

    // N12 S1 (M4): the session stamp. The budget is measured from the stamp the `--full` flow took before the graph
    // build, so time spent before the first pair (graph build, Stryker install) counts against it.
    [Fact]
    public async Task IteratePairs_AStampOlderThanTheBudget_StartsNoPairAndNamesAllPairsSkippedAsync()
    {
        AutoAdvanceClock clock = new();
        long stamp = clock.GetTimestamp();
        clock.Advance(TimeSpan.FromMinutes(20));

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, TimeSpan.FromMinutes(15), stamp, _signal.Token);

        Assert.Empty(_calls);
        Assert.Equal(["A.Tests x ProdX.csproj", "A.Tests x ProdY.csproj", "B.Tests x ProdX.csproj"], iteration.SkippedForBudget);
        Assert.Equal(0, iteration.FinishedPairs);
        Assert.Null(iteration.OverrunForBudget);
        Assert.False(iteration.Interrupted);
        Assert.False(iteration.ToolFailure);
    }

    [Fact]
    public async Task IteratePairs_WithoutAStamp_TheBudgetStartsAtTheFirstPairAsync()
    {
        AutoAdvanceClock clock = new();
        clock.Advance(TimeSpan.FromMinutes(20));

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, TimeSpan.FromMinutes(15), budgetStarted: null, _signal.Token);

        Assert.Equal(2, _calls.Count);
        Assert.Equal(["B.Tests x ProdX.csproj"], iteration.SkippedForBudget);
    }

    [Fact]
    public async Task IteratePairs_AStampCountsThePrePairTimeAgainstTheBudgetAsync()
    {
        AutoAdvanceClock clock = new();
        long stamp = clock.GetTimestamp();
        clock.Advance(TimeSpan.FromMinutes(12));

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, TimeSpan.FromMinutes(15), stamp, _signal.Token);

        // 12 minutes are gone before the first pair: it starts (12 < 15), ends at 22, and the second pair is skipped.
        Assert.Equal([("A.Tests", ProdX)], _calls);
        Assert.Equal(["A.Tests x ProdY.csproj", "B.Tests x ProdX.csproj"], iteration.SkippedForBudget);
        Assert.Equal("A.Tests x ProdX.csproj", iteration.OverrunForBudget);
    }

    [Fact]
    public async Task IteratePairs_APairThatEndsAfterTheExpiry_IsNamedAsTheOverrunAsync()
    {
        AutoAdvanceClock clock = new();
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, TimeSpan.FromMinutes(15), budgetStarted: null, _signal.Token);

        // The second pair starts at 10 minutes (inside the budget) and ends at 20: it is the one that ran past the expiry.
        Assert.Equal(["B.Tests x ProdX.csproj"], iteration.SkippedForBudget);
        Assert.Equal("A.Tests x ProdY.csproj", iteration.OverrunForBudget);
    }

    [Fact]
    public async Task IteratePairs_TheLastPairEndingAfterTheExpiry_IsTheOverrunAndNothingIsSkippedAsync()
    {
        AutoAdvanceClock clock = new();
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, TimeSpan.FromMinutes(25), budgetStarted: null, _signal.Token);

        // The third pair starts at 20 minutes (inside 25) and ends at 30.
        Assert.Equal(3, _calls.Count);
        Assert.Null(iteration.SkippedForBudget);
        Assert.Equal(3, iteration.FinishedPairs);
        Assert.Equal("B.Tests x ProdX.csproj", iteration.OverrunForBudget);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(31)]
    public async Task IteratePairs_ABudgetNotSpentOrNoBudget_NamesNoOverrunAsync(int? minutes)
    {
        TimeSpan? budget = minutes is int m ? TimeSpan.FromMinutes(m) : null;

        AutoAdvanceClock clock = new();
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock), RepositoryRoot, TempRoot, clock, budget, budgetStarted: null, _signal.Token);

        Assert.Null(iteration.OverrunForBudget);
    }

    [Fact]
    public async Task IteratePairs_AToolFailureAfterTheExpiry_NamesNoOverrunAsync()
    {
        AutoAdvanceClock clock = new();
        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs, _install, BudgetPlan(clock, Answer.ToolFailure), RepositoryRoot, TempRoot, clock, TimeSpan.FromMinutes(5), budgetStarted: null, _signal.Token);

        Assert.True(iteration.ToolFailure);
        Assert.Null(iteration.OverrunForBudget);
    }

    [Fact]
    public async Task IteratePairs_ASignalAfterTheExpiry_NamesNoOverrunAsync()
    {
        AutoAdvanceClock clock = new();

        MutateCommand.PairIteration iteration = await MutateCommand.IteratePairsAsync(
            _threePairs,
            _install,
            MutateCommand.PairRunPlan.Affected(async (_, _, _, _) =>
            {
                clock.Advance(TimeSpan.FromMinutes(10));
                await _signal.CancelAsync();
                return MutateCommand.PairOutcome.Run(MutationFixtures.Run(MutationFixtures.Mutant("src/Prod/A.cs", 1, "Killed")));
            }),
            RepositoryRoot,
            TempRoot,
            clock,
            TimeSpan.FromMinutes(5),
            clock.GetTimestamp(),
            _signal.Token);

        Assert.True(iteration.Interrupted);
        Assert.Null(iteration.OverrunForBudget);
    }

    [Fact]
    public void BuildBudgetOverrunNote_NamesThePairThatRanPastTheExpiry()
    {
        string note = MutateCommand.BuildBudgetOverrunNote("A.Tests x ProdY.csproj");

        Assert.Equal("time budget overrun: the run of A.Tests x ProdY.csproj finished after the session budget expired", note);
    }
}
