using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// How <c>--add-new</c> folds the <c>would add</c> rows into the entries (0004 R-067), for every metric, and the order of the entries.
/// </summary>
public sealed class DebtExecutionBuilderTests
{
    private static readonly string[] _metrics = ["cyclomatic_complexity", "maintainability_index", "class_coupling", "depth_of_inheritance"];

    private static DebtReportRow Over(string project, string symbol, string metric, int value)
        => new(Project: project, Symbol: symbol, Metric: metric, Value: value, Threshold: 1, Recorded: null, New: null);

    private static DebtMergeOutcome Outcome(IReadOnlyList<MetricDebtDraftEntry> entries, params DebtReportRow[] wouldAdd)
        => new(entries, new DebtReport(added: [], wouldAdd: wouldAdd, regressed: [], reduced: [], paid: [], paidNotApplicable: [], notMeasured: []));

    private static int? Of(MetricDebtDraftEntry entry, string metric)
    {
        return metric switch
        {
            "cyclomatic_complexity" => entry.CyclomaticComplexity,
            "maintainability_index" => entry.MaintainabilityIndex,
            "class_coupling" => entry.ClassCoupling,
            _ => entry.DepthOfInheritance,
        };
    }

    [Fact]
    public void Build_WithoutAddNewTheEntriesAndTheWouldAddRowsAreKept()
    {
        DebtMergeOutcome merge = Outcome([Draft.Debt("A", "T:A.X", cyclomatic: 20)], Over("A", "T:A.Y", "class_coupling", 90));

        DebtExecution execution = DebtExecutionBuilder.Build(merge, addNew: false);

        Assert.Equal(merge.Entries, execution.Entries);
        Assert.Empty(execution.Report.Added);
        _ = Assert.Single(execution.Report.WouldAdd);
    }

    [Fact]
    public void Build_AddNewWithoutWouldAddRowsChangesNothing()
    {
        DebtMergeOutcome merge = Outcome([Draft.Debt("A", "T:A.X", cyclomatic: 20)]);

        DebtExecution execution = DebtExecutionBuilder.Build(merge, addNew: true);

        Assert.Equal(merge.Entries, execution.Entries);
        Assert.Empty(execution.Report.Added);
        Assert.Empty(execution.Report.WouldAdd);
    }

    [Theory]
    [InlineData("cyclomatic_complexity")]
    [InlineData("maintainability_index")]
    [InlineData("class_coupling")]
    [InlineData("depth_of_inheritance")]
    public void Build_AddNewCreatesAnEntryWithOnlyTheMetricOfTheRow(string metric)
    {
        DebtMergeOutcome merge = Outcome([], Over("A", "T:A.New", metric, 42));

        DebtExecution execution = DebtExecutionBuilder.Build(merge, addNew: true);

        MetricDebtDraftEntry entry = Assert.Single(execution.Entries);
        Assert.Equal(("A", "T:A.New"), (entry.Project, entry.Symbol));
        foreach (string other in _metrics)
        {
            Assert.Equal(other == metric ? 42 : null, Of(entry, other));
        }

        _ = Assert.Single(execution.Report.Added);
        Assert.Empty(execution.Report.WouldAdd);
    }

    [Theory]
    [InlineData("cyclomatic_complexity")]
    [InlineData("maintainability_index")]
    [InlineData("class_coupling")]
    [InlineData("depth_of_inheritance")]
    public void Build_AddNewSetsTheMetricOfTheRowOnAnExistingEntryAndKeepsTheOthers(string metric)
    {
        string kept = metric is "cyclomatic_complexity" ? "class_coupling" : "cyclomatic_complexity";
        MetricDebtDraftEntry existing = kept is "class_coupling"
            ? Draft.Debt("A", "T:A.X", coupling: 99)
            : Draft.Debt("A", "T:A.X", cyclomatic: 99);

        DebtExecution execution = DebtExecutionBuilder.Build(Outcome([existing], Over("A", "T:A.X", metric, 42)), addNew: true);

        MetricDebtDraftEntry entry = Assert.Single(execution.Entries);
        Assert.Equal(42, Of(entry, metric));
        Assert.Equal(99, Of(entry, kept));
    }

    [Fact]
    public void Build_AddNewKeepsTheEntriesSortedOrdinally()
    {
        DebtMergeOutcome merge = Outcome(
            [Draft.Debt("B", "T:B.X", cyclomatic: 20), Draft.Debt("A", "T:A.Z", cyclomatic: 20)],
            Over("B", "T:B.A", "class_coupling", 90),
            Over("A", "T:A.B", "class_coupling", 90));

        DebtExecution execution = DebtExecutionBuilder.Build(merge, addNew: true);

        Assert.Equal(
            [("A", "T:A.B"), ("A", "T:A.Z"), ("B", "T:B.A"), ("B", "T:B.X")],
            execution.Entries.Select(e => (e.Project, e.Symbol)));
    }

    [Fact]
    public void Comparer_HandlesNullsEqualReferencesAndBothOrders()
    {
        MetricDebtDraftEntryComparer comparer = MetricDebtDraftEntryComparer.Instance;
        MetricDebtDraftEntry a = Draft.Debt("A", "T:A.X");
        MetricDebtDraftEntry sameKey = Draft.Debt("A", "T:A.X", cyclomatic: 5);

        Assert.Equal(0, comparer.Compare(x: null, y: null));
        Assert.Equal(0, comparer.Compare(x: a, y: a));
        Assert.Equal(0, comparer.Compare(x: a, y: sameKey));
        Assert.True(comparer.Compare(x: null, y: a) < 0);
        Assert.True(comparer.Compare(x: a, y: null) > 0);
        Assert.True(comparer.Compare(x: a, y: Draft.Debt("B", "T:A.A")) < 0);
        Assert.True(comparer.Compare(x: Draft.Debt("B", "T:A.A"), y: a) > 0);
        Assert.True(comparer.Compare(x: a, y: Draft.Debt("A", "T:A.Y")) < 0);
        Assert.True(comparer.Compare(x: Draft.Debt("A", "T:A.Y"), y: a) > 0);
    }
}
