using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;
using static Sy11a.Arch.SmallTests.DebtHarness;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The merge of the manifest's metric debt with the current measurement, and what <c>--add-new</c> makes of it (0004 R-067, R-068).
/// </summary>
public sealed class DebtMergeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Paid_AMetricWithinTheThresholdIsRemovedAndTheEntryGoesWithItsLastMetricAsync()
    {
        DebtExecution execution = await ExecuteAsync(
            [Rules()],
            [
                Entry("App", Id("Small"), cyclomatic: 40),
                Entry("App", Id("Mid"), cyclomatic: 61, maintainability: 12),
            ],
            addNew: false,
            Token);

        Assert.Null(Find(execution, "App", Id("Small")));
        MetricDebtDraftEntry mid = Find(execution, "App", Id("Mid"))!;
        Assert.Equal(61, mid.CyclomaticComplexity);
        Assert.Null(mid.MaintainabilityIndex);
        DebtReportRow small = Row(execution.Report.Paid, Id("Small"), "cyclomatic_complexity");
        Assert.Equal(40, small.Recorded);
        Assert.Equal(4, small.Value);
        Assert.Equal(15, small.Threshold);
        DebtReportRow maintainability = Row(execution.Report.Paid, Id("Mid"), "maintainability_index");
        Assert.Equal(12, maintainability.Recorded);
        Assert.Equal(23, maintainability.Value);
        Assert.Equal(2, execution.Report.Paid.Count);
    }

    [Fact]
    public async Task Paid_ASymbolThatIsGoneIsRemovedAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [Entry("App", Id("Vanished"), cyclomatic: 40, coupling: 50)], addNew: false, Token);

        Assert.Null(Find(execution, "App", Id("Vanished")));
        Assert.Equal(["class_coupling", "cyclomatic_complexity"], execution.Report.Paid.Where(r => r.Symbol == Id("Vanished")).Select(r => r.Metric).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task Reduced_ARecordedValueWorseThanTheCurrentOneIsLoweredToItAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [Entry("App", Id("Validate"), cyclomatic: 40)], addNew: false, Token);

        Assert.Equal(31, Find(execution, "App", Id("Validate"))!.CyclomaticComplexity);
        DebtReportRow row = Row(execution.Report.Reduced, Id("Validate"), "cyclomatic_complexity");
        Assert.Equal(40, row.Recorded);
        Assert.Equal(31, row.New);
        Assert.Empty(execution.Report.Regressed);
    }

    [Fact]
    public async Task Reduced_ForTheMaintainabilityIndexLowerIsWorseSoTheRecordedValueGoesUpToTheCurrentOneAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [Entry("App", Id("Big"), cyclomatic: 101, maintainability: 5)], addNew: false, Token);

        MetricDebtDraftEntry big = Find(execution, "App", Id("Big"))!;
        Assert.Equal(11, big.MaintainabilityIndex);
        Assert.Equal(101, big.CyclomaticComplexity);
        DebtReportRow row = Row(execution.Report.Reduced, Id("Big"), "maintainability_index");
        Assert.Equal(5, row.Recorded);
        Assert.Equal(11, row.New);
        Assert.Empty(execution.Report.Regressed);
    }

    [Fact]
    public async Task Regressed_AValueWorseThanRecordedIsNotRaisedAndIsReportedAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [Entry("App", Id("Validate"), cyclomatic: 20)], addNew: false, Token);

        Assert.Equal(20, Find(execution, "App", Id("Validate"))!.CyclomaticComplexity);
        DebtReportRow row = Row(execution.Report.Regressed, Id("Validate"), "cyclomatic_complexity");
        Assert.Equal(31, row.Value);
        Assert.Equal(20, row.Recorded);
        Assert.True(execution.Report.HasOutstandingFailures);
    }

    [Fact]
    public async Task Regressed_ForTheMaintainabilityIndexARecordedValueAboveTheCurrentOneIsKeptAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [Entry("App", Id("Big"), cyclomatic: 101, maintainability: 15)], addNew: false, Token);

        Assert.Equal(15, Find(execution, "App", Id("Big"))!.MaintainabilityIndex);
        DebtReportRow row = Row(execution.Report.Regressed, Id("Big"), "maintainability_index");
        Assert.Equal(11, row.Value);
        Assert.Equal(15, row.Recorded);
    }

    [Fact]
    public async Task WouldAdd_WithoutAddNewANewViolationIsReportedAndNotWrittenAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [], addNew: false, Token);

        Assert.Null(Find(execution, "App", Id("Validate")));
        DebtReportRow row = Row(execution.Report.WouldAdd, Id("Validate"), "cyclomatic_complexity");
        Assert.Equal(31, row.Value);
        Assert.Equal(15, row.Threshold);
        Assert.Empty(execution.Report.Added);
        Assert.True(execution.Report.HasOutstandingFailures);
    }

    [Fact]
    public async Task WouldAdd_WithAddNewTheViolationIsWrittenAndListedUnderAddedAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [], addNew: true, Token);

        Assert.Equal(31, Find(execution, "App", Id("Validate"))!.CyclomaticComplexity);
        MetricDebtDraftEntry big = Find(execution, "App", Id("Big"))!;
        Assert.Equal(101, big.CyclomaticComplexity);
        Assert.Equal(11, big.MaintainabilityIndex);
        DebtReportRow row = Row(execution.Report.Added, Id("Validate"), "cyclomatic_complexity");
        Assert.Equal(31, row.Value);
        Assert.Empty(execution.Report.WouldAdd);
        Assert.False(execution.Report.HasOutstandingFailures);
    }

    [Fact]
    public async Task WouldAdd_ANewMetricOfAnExistingEntryIsAddedToItOnlyWithAddNewAsync()
    {
        MetricDebtEntry existing = Entry("App", Id("Big"), cyclomatic: 101);

        DebtExecution shrinkOnly = await ExecuteAsync([Rules()], [existing], addNew: false, Token);
        DebtExecution adding = await ExecuteAsync([Rules()], [existing], addNew: true, Token);

        MetricDebtDraftEntry kept = Find(shrinkOnly, "App", Id("Big"))!;
        Assert.Equal(101, kept.CyclomaticComplexity);
        Assert.Null(kept.MaintainabilityIndex);
        Assert.Equal(11, Row(shrinkOnly.Report.WouldAdd, Id("Big"), "maintainability_index").Value);
        MetricDebtDraftEntry grown = Find(adding, "App", Id("Big"))!;
        Assert.Equal(101, grown.CyclomaticComplexity);
        Assert.Equal(11, grown.MaintainabilityIndex);
        Assert.Equal(11, Row(adding.Report.Added, Id("Big"), "maintainability_index").Value);
        Assert.DoesNotContain(adding.Report.Added, r => r.Symbol == Id("Big") && r.Metric is "cyclomatic_complexity");
    }

    [Fact]
    public async Task NotMeasured_EntriesOfAProjectThatWasNotLoadedAreKeptUnchangedAndReportedAsync()
    {
        DebtExecution execution = await ExecuteAsync(
            [Rules()],
            [
                Entry("Other", "M:Other.Thing.Run", cyclomatic: 40, maintainability: 9),
                Entry("App", Id("Validate"), cyclomatic: 31),
            ],
            addNew: false,
            Token);

        Assert.Equal(Draft.Debt("Other", "M:Other.Thing.Run", cyclomatic: 40, maintainability: 9), Find(execution, "Other", "M:Other.Thing.Run"));
        Assert.Equal(
            [("cyclomatic_complexity", 40), ("maintainability_index", 9)],
            execution.Report.NotMeasured.Select(r => (r.Metric, r.Recorded!.Value)).Order());
        Assert.All(execution.Report.NotMeasured, r => Assert.Equal(("Other", "M:Other.Thing.Run"), (r.Project, r.Symbol)));
        Assert.DoesNotContain(execution.Report.Paid, r => r.Project is "Other");
    }

    [Fact]
    public async Task Entries_AreSortedOrdinallyByProjectThenSymbolAsync()
    {
        DebtExecution execution = await ExecuteAsync(
            [Rules("Zeta"), Rules("Alpha")],
            [
                Entry("Zeta", Id("Validate"), cyclomatic: 31),
                Entry("Zeta", Id("Big"), cyclomatic: 101),
                Entry("Other", "M:Other.B.Run", cyclomatic: 40),
                Entry("Alpha", Id("Validate"), cyclomatic: 31),
                Entry("Other", "M:Other.A.Run", cyclomatic: 40),
                Entry("Alpha", Id("Big"), cyclomatic: 101),
            ],
            addNew: false,
            Token);

        (string Project, string Symbol)[] keys = [.. execution.Entries.Select(e => (e.Project, e.Symbol))];
        Assert.Equal(
            [
                ("Alpha", Id("Big")),
                ("Alpha", Id("Validate")),
                ("Other", "M:Other.A.Run"),
                ("Other", "M:Other.B.Run"),
                ("Zeta", Id("Big")),
                ("Zeta", Id("Validate")),
            ],
            keys.Where(k => k.Project is "Alpha" or "Other" or "Zeta" && k.Symbol.StartsWith("M:", StringComparison.Ordinal)));
        Assert.Equal(keys.Order(), keys);
    }

    [Fact]
    public async Task Entries_AddedEntriesAreSortedIntoTheListAsync()
    {
        DebtExecution execution = await ExecuteAsync(
            [Rules("Zeta"), Rules("Alpha")],
            [Entry("Zeta", Id("Validate"), cyclomatic: 31)],
            addNew: true,
            Token);

        (string Project, string Symbol)[] keys = [.. execution.Entries.Select(e => (e.Project, e.Symbol))];
        Assert.Equal(keys.Order(), keys);
        Assert.Contains(("Alpha", Id("Validate")), keys);
        Assert.Equal(("Alpha", "Zeta"), (keys[0].Project, keys[^1].Project));
    }

    [Fact]
    public async Task PaidNotApplicable_AMetricThatDoesNotApplyToTheSymbolIsRemovedAndReportedSeparatelyAsync()
    {
        DebtExecution execution = await ExecuteAsync([Rules()], [Entry("App", Id("Validate"), cyclomatic: 31, depth: 5)], addNew: false, Token);

        Assert.Equal(31, Find(execution, "App", Id("Validate"))!.CyclomaticComplexity);
        Assert.Null(Find(execution, "App", Id("Validate"))!.DepthOfInheritance);
        DebtReportRow row = Row(execution.Report.PaidNotApplicable, Id("Validate"), "depth_of_inheritance");
        Assert.Equal(5, row.Recorded);
        Assert.DoesNotContain(execution.Report.Paid, r => r.Symbol == Id("Validate"));
    }
}
