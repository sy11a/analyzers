using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class VacuityVerdictTests
{
    private const string Key = "Ns.Outer+Inner.Row";
    private const string Reason = "guards the narrowing fix";

    private static VacuityCandidate Fact(string? pins = null) =>
        new(Key, "tests/X.cs", 10, IsTheory: false, InlineDataCount: 0, BaseInlineDataCount: 0, OnlyInlineData: false, pins);

    private static VacuityCandidate NewTheory(string? pins = null) =>
        new(Key, "tests/X.cs", 10, IsTheory: true, InlineDataCount: 3, BaseInlineDataCount: null, OnlyInlineData: true, pins);

    private static VacuityCandidate InlineTheory(int head, int baseCount) =>
        new(Key, "tests/X.cs", 10, IsTheory: true, head, baseCount, OnlyInlineData: true, PinsReason: null);

    private static VacuityCandidate OtherTheory() =>
        new(Key, "tests/X.cs", 10, IsTheory: true, InlineDataCount: 0, BaseInlineDataCount: 2, OnlyInlineData: false, PinsReason: null);

    private static TrxTestResult Row(string outcome, string name = "Row", string? message = null, string key = Key) =>
        new(name, outcome, message, key);

    private static BaseRunEvidence Ran(params TrxTestResult[] rows) => BaseRunEvidence.Ran(rows);

    private static VacuityVerdict Decide(VacuityCandidate candidate, params TrxTestResult[] rows) =>
        VacuityVerdict.Decide(candidate, Ran(rows));

    [Fact]
    public void FactThatFailsOnBase_Shows()
        => Assert.Equal(VacuityOutcome.Shows, Decide(Fact(), Row("Failed")).Outcome);

    [Fact]
    public void FactThatPassesOnBase_IsVacuous()
    {
        VacuityVerdict verdict = Decide(Fact(), Row("Passed"));

        Assert.Equal(VacuityOutcome.Vacuous, verdict.Outcome);
        Assert.Null(verdict.UnrunKind);
    }

    [Fact]
    public void PinnedFactThatPasses_IsPinned()
        => Assert.Equal(VacuityOutcome.Pinned, Decide(Fact(Reason), Row("Passed")).Outcome);

    [Fact]
    public void PinnedFactThatFails_MarkerNotNeeded()
        => Assert.Equal(VacuityOutcome.PinnedMarkerNotNeeded, Decide(Fact(Reason), Row("Failed")).Outcome);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("too short")]
    public void ShortOrBlankReason_IsNoMarker(string? reason)
        => Assert.Equal(VacuityOutcome.Vacuous, Decide(Fact(reason), Row("Passed")).Outcome);

    [Fact]
    public void RowMissingFromTrx_IsUnrunNeverShows()
    {
        VacuityVerdict verdict = Decide(Fact(), Row("Failed", key: "Ns.Outer+Inner.Other"), Row("Passed", key: "Ns.Outer+Inner.Third"));

        Assert.Equal(VacuityOutcome.Unrun, verdict.Outcome);
        Assert.Equal(VacuityUnrunKind.MissingFromTrx, verdict.UnrunKind);
    }

    [Fact]
    public void EmptyTrx_IsUnrun()
        => Assert.Equal(VacuityUnrunKind.MissingFromTrx, Decide(Fact()).UnrunKind);

    [Fact]
    public void NotExecutedRow_IsUnrunNeverShows()
    {
        VacuityVerdict verdict = Decide(Fact(), Row("NotExecuted"));

        Assert.Equal(VacuityOutcome.Unrun, verdict.Outcome);
        Assert.Equal(VacuityUnrunKind.NotExecuted, verdict.UnrunKind);
    }

    [Fact]
    public void PinnedRowNotExecuted_IsUnrun()
        => Assert.Equal(VacuityOutcome.Unrun, Decide(Fact(Reason), Row("NotExecuted")).Outcome);

    [Fact]
    public void BuildFailed_IsUnrunWithItsCodes() => AssertNotRun(VacuityUnrunKind.BuildFailed, "CS0246, CS1061");

    [Fact]
    public void LargeTier_IsUnrun() => AssertNotRun(VacuityUnrunKind.LargeTier, "large tier is not checked");

    [Fact]
    public void TimeGuard_IsUnrun() => AssertNotRun(VacuityUnrunKind.TimeGuard, "the vacuity time guard fired");

    private static void AssertNotRun(VacuityUnrunKind kind, string detail)
    {
        VacuityVerdict verdict = VacuityVerdict.Decide(Fact(), BaseRunEvidence.NotRun(kind, detail));

        Assert.Equal(VacuityOutcome.Unrun, verdict.Outcome);
        Assert.Equal(kind, verdict.UnrunKind);
        Assert.Equal(detail, verdict.UnrunDetail);
    }

    [Fact]
    public void PinnedRowWithFailedBuild_IsUnrun()
    {
        Assert.Equal(VacuityOutcome.Unrun,
            VacuityVerdict.Decide(Fact(Reason), BaseRunEvidence.NotRun(VacuityUnrunKind.BuildFailed, "CS0103")).Outcome);
    }

    [Fact]
    public void BrokenClass_AllRowsFailWithTheSameFixtureFailure_IsUnrun()
    {
        VacuityVerdict verdict = Decide(Fact(),
            Row("Failed", "Row", "Class fixture type 'Ns.Fx' threw in its constructor.\nat A"),
            Row("Failed", "Other", "Class fixture type 'Ns.Fx' threw in its constructor.\nat B", key: "Ns.Outer+Inner.Other"));

        Assert.Equal(VacuityOutcome.Unrun, verdict.Outcome);
        Assert.Equal(VacuityUnrunKind.BrokenClass, verdict.UnrunKind);
    }

    [Fact]
    public void RowsThatAllFailWithTheSameAssertionMessage_ShowTheChange()
    {
        VacuityVerdict verdict = Decide(Fact(),
            Row("Failed", "Row", "Assert.Equal() Failure: Values differ\nExpected: 1\nActual:   0"),
            Row("Failed", "Other", "Assert.Equal() Failure: Values differ\nExpected: 2\nActual:   0", key: "Ns.Outer+Inner.Other"));

        Assert.Equal(VacuityOutcome.Shows, verdict.Outcome);
        Assert.Null(verdict.UnrunKind);
    }

    [Fact]
    public void RowsThatAllFailWithTheSameNonFixtureMessage_ShowTheChange()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(Fact(),
            Row("Failed", "Row", "boom"),
            Row("Failed", "Other", "boom", key: "Ns.Outer+Inner.Other")).Outcome);
    }

    [Fact]
    public void NewTheory_APassingRowSettlesVacuousEvenWithANotExecutedRow()
    {
        VacuityVerdict verdict = Decide(NewTheory(),
            Row("Failed", "Row(a)"), Row("Passed", "Row(b)"), Row("NotExecuted", "Row(c)"));

        Assert.Equal(VacuityOutcome.Vacuous, verdict.Outcome);
        Assert.Equal(["Row(b)"], verdict.PassingRows);
    }

    [Fact]
    public void NewTheory_NotExecutedRowsAndNoPassingRow_StillUnrun()
    {
        Assert.Equal(VacuityUnrunKind.NotExecuted, Decide(NewTheory(),
            Row("Failed", "Row(a)"), Row("NotExecuted", "Row(b)"), Row("NotExecuted", "Row(c)")).UnrunKind);
    }

    [Fact]
    public void ClassWithDifferentFirstLines_IsNotBroken()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(Fact(),
            Row("Failed", "Row", "Expected 1 but found 0"),
            Row("Failed", "Other", "Expected 2 but found 0", key: "Ns.Outer+Inner.Other")).Outcome);
    }

    [Fact]
    public void ClassWithAPassingRow_IsNotBroken()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(Fact(),
            Row("Failed", "Row", "boom"),
            Row("Passed", "Other", key: "Ns.Outer+Inner.Other")).Outcome);
    }

    [Fact]
    public void ClassOfOneFailingRow_IsNotBroken()
        => Assert.Equal(VacuityOutcome.Shows, Decide(Fact(), Row("Failed", "Row", "boom")).Outcome);

    [Fact]
    public void FailedRowsWithoutMessages_AreNotBroken()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(Fact(),
            Row("Failed"),
            Row("Failed", "Other", key: "Ns.Outer+Inner.Other")).Outcome);
    }

    [Fact]
    public void RowsOfAnotherClass_DoNotCountForTheBrokenClassControl()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(Fact(),
            Row("Failed", "Row", "boom"),
            Row("Passed", "Else", key: "Ns.Outer+Inner2.Else"),
            Row("Failed", "Other", "boom", key: "Ns.Outer+Inner2.Other")).Outcome);
    }

    [Fact]
    public void NewTheory_EveryDataRowFails_Shows()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(NewTheory(),
            Row("Failed", "Row(a)"), Row("Failed", "Row(b)"), Row("Failed", "Row(c)")).Outcome);
    }

    [Fact]
    public void NewTheory_OneDataRowPasses_IsVacuousAndNamesIt()
    {
        VacuityVerdict verdict = Decide(NewTheory(),
            Row("Failed", "Row(a)"), Row("Passed", "Row(b)"), Row("Failed", "Row(c)"));

        Assert.Equal(VacuityOutcome.Vacuous, verdict.Outcome);
        Assert.Equal(3, verdict.RequiredFailures);
        Assert.Equal(2, verdict.FailedRows);
        Assert.Equal(["Row(b)"], verdict.PassingRows);
    }

    [Fact]
    public void NewTheory_ADataRowNotExecuted_IsUnrun()
    {
        Assert.Equal(VacuityUnrunKind.NotExecuted, Decide(NewTheory(),
            Row("Failed", "Row(a)"), Row("NotExecuted", "Row(b)"), Row("Failed", "Row(c)")).UnrunKind);
    }

    [Fact]
    public void NewPinnedTheory_AllPass_IsPinned()
    {
        Assert.Equal(VacuityOutcome.Pinned, Decide(NewTheory(Reason),
            Row("Passed", "Row(a)"), Row("Passed", "Row(b)")).Outcome);
    }

    [Fact]
    public void InlineTheoryWithKAdded_KFail_Shows()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(InlineTheory(head: 5, baseCount: 3),
            Row("Passed", "Row(a)"), Row("Passed", "Row(b)"), Row("Passed", "Row(c)"),
            Row("Failed", "Row(d)"), Row("Failed", "Row(e)")).Outcome);
    }

    [Fact]
    public void InlineTheoryWithKAdded_FewerThanKFail_IsVacuousAndNamesThePassingRows()
    {
        VacuityVerdict verdict = Decide(InlineTheory(head: 5, baseCount: 3),
            Row("Passed", "Row(a)"), Row("Passed", "Row(b)"), Row("Passed", "Row(c)"),
            Row("Failed", "Row(d)"), Row("Passed", "Row(e)"));

        Assert.Equal(VacuityOutcome.Vacuous, verdict.Outcome);
        Assert.Equal(2, verdict.RequiredFailures);
        Assert.Equal(1, verdict.FailedRows);
        Assert.Contains("Row(e)", verdict.PassingRows, StringComparer.Ordinal);
    }

    [Fact]
    public void InlineTheoryWithKAdded_MoreFailuresThanKPass_Shows()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(InlineTheory(head: 4, baseCount: 3),
            Row("Failed", "Row(a)"), Row("Failed", "Row(b)"), Row("Passed", "Row(c)"), Row("Passed", "Row(d)")).Outcome);
    }

    [Fact]
    public void InlineTheoryWithNothingAdded_NeedsOneFailure()
    {
        Assert.Equal(1, Decide(InlineTheory(head: 3, baseCount: 3), Row("Passed"), Row("Passed")).RequiredFailures);
        Assert.Equal(VacuityOutcome.Shows, Decide(InlineTheory(head: 3, baseCount: 3), Row("Passed"), Row("Failed", "Row(b)")).Outcome);
    }

    [Fact]
    public void InlineTheoryWithDataRemoved_NeedsOneFailure()
        => Assert.Equal(1, Decide(InlineTheory(head: 2, baseCount: 3), Row("Passed"), Row("Passed")).RequiredFailures);

    [Fact]
    public void InlineTheory_MissingDataRowNotExecuted_IsUnrunWhenTheCountIsUnmet()
    {
        Assert.Equal(VacuityUnrunKind.NotExecuted, Decide(InlineTheory(head: 5, baseCount: 3),
            Row("Passed", "Row(a)"), Row("Failed", "Row(b)"), Row("NotExecuted", "Row(c)")).UnrunKind);
    }

    [Fact]
    public void InlineTheory_CountMetDespiteANotExecutedRow_Shows()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(InlineTheory(head: 4, baseCount: 3),
            Row("Failed", "Row(a)"), Row("NotExecuted", "Row(b)"), Row("Passed", "Row(c)")).Outcome);
    }

    [Fact]
    public void OtherChangedTheory_OneFailureIsEnough()
    {
        Assert.Equal(VacuityOutcome.Shows, Decide(OtherTheory(),
            Row("Passed", "Row(a)"), Row("Failed", "Row(b)"), Row("Passed", "Row(c)")).Outcome);
    }

    [Fact]
    public void OtherChangedTheory_NoFailure_IsVacuous()
        => Assert.Equal(VacuityOutcome.Vacuous, Decide(OtherTheory(), Row("Passed", "Row(a)"), Row("Passed", "Row(b)")).Outcome);

    [Fact]
    public void RequiredCountIsCappedAtTheRowsTheTrxHolds()
        => Assert.Equal(VacuityOutcome.Shows, Decide(InlineTheory(head: 6, baseCount: 1), Row("Failed", "Row(a)"), Row("Failed", "Row(b)")).Outcome);

    [Fact]
    public void CandidateIsNew_OnlyWithoutABaseCount()
    {
        Assert.True(NewTheory().IsNew);
        Assert.False(InlineTheory(2, 1).IsNew);
    }
}
