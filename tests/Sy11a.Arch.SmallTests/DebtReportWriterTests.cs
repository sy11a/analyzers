using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// What <c>debt</c> prints (0004 R-067): the sections in a fixed order, the prominent header for added debt, and the counts.
/// </summary>
public sealed class DebtReportWriterTests
{
    private const string Metric = "cyclomatic_complexity";

    private static readonly DebtReportRow[] _none = [];

    private static DebtReportRow Over(string symbol, int value, int? recorded = null)
        => Row("App", symbol, Metric, value, threshold: 15, recorded);

    private static DebtReportRow Row(string project, string symbol, string metric, int? value, int? threshold, int? recorded, int? replacement = null)
        => new(Project: project, Symbol: symbol, Metric: metric, Value: value, Threshold: threshold, Recorded: recorded, New: replacement);

    private static DebtReport Report(
        IReadOnlyList<DebtReportRow>? added = null,
        IReadOnlyList<DebtReportRow>? wouldAdd = null,
        IReadOnlyList<DebtReportRow>? regressed = null,
        IReadOnlyList<DebtReportRow>? reduced = null,
        IReadOnlyList<DebtReportRow>? paid = null,
        IReadOnlyList<DebtReportRow>? paidNotApplicable = null,
        IReadOnlyList<DebtReportRow>? notMeasured = null)
        => new(added: added ?? _none, wouldAdd: wouldAdd ?? _none, regressed: regressed ?? _none, reduced: reduced ?? _none, paid: paid ?? _none, paidNotApplicable: paidNotApplicable ?? _none, notMeasured: notMeasured ?? _none);

    private static string[] Lines(DebtReport report)
    {
        using StringWriter writer = new();
        DebtReportWriter.Write(report, writer);
        return writer.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    }

    [Fact]
    public void Write_PrintsEverySectionInTheDocumentedOrderThenTheCounts()
    {
        DebtReport report = Report(
            added: [Over("M:A.Added", 31)],
            wouldAdd: [Over("M:A.WouldAdd", 32)],
            regressed: [Over("M:A.Regressed", 33, recorded: 20)],
            reduced: [Row("App", "M:A.Reduced", Metric, value: null, threshold: 15, recorded: 40, replacement: 31)],
            paid: [Over("M:A.Paid", 4, recorded: 40)],
            paidNotApplicable: [Row("App", "M:A.NotApplicable", "depth_of_inheritance", value: null, threshold: null, recorded: 7)],
            notMeasured: [Row("Other", "M:O.Run", "maintainability_index", value: null, threshold: null, recorded: 9)]);

        string[] lines = Lines(report);

        Assert.Equal(
            [
                "ADDED DEBT (review each entry):",
                "added: App M:A.Added cyclomatic_complexity value=31 threshold=15",
                "would add: App M:A.WouldAdd cyclomatic_complexity value=32 threshold=15",
                "regressed: App M:A.Regressed cyclomatic_complexity value=33 threshold=15 debt=20",
                "reduced: App M:A.Reduced cyclomatic_complexity 40->31 (threshold=15)",
                "paid: App M:A.Paid cyclomatic_complexity value=4 threshold=15 debt=40",
                "paid (not applicable): App M:A.NotApplicable depth_of_inheritance 7",
                "not measured: Other M:O.Run maintainability_index 9",
                "counts: added=1 would_add=1 regressed=1 reduced=1 paid=1 paid_not_applicable=1 not_measured=1",
            ],
            lines);
    }

    [Fact]
    public void Write_TheAddedHeaderAppearsOnlyWithAddedRows()
    {
        DebtReport withoutAdded = Report(wouldAdd: [Over("M:A.WouldAdd", 32)], paid: [Over("M:A.Paid", 4, recorded: 40)]);
        DebtReport withAdded = Report(added: [Over("M:A.Added", 31), Over("M:A.AlsoAdded", 32)], paid: [Over("M:A.Paid", 4, recorded: 40)]);

        string[] without = Lines(withoutAdded);
        string[] with = Lines(withAdded);

        Assert.DoesNotContain(without, l => l.Contains("ADDED DEBT", StringComparison.Ordinal));
        Assert.DoesNotContain(without, l => l.StartsWith("added:", StringComparison.Ordinal));
        Assert.Equal("ADDED DEBT (review each entry):", with[0]);
        _ = Assert.Single(with, l => l.Contains("ADDED DEBT", StringComparison.Ordinal));
        Assert.StartsWith("added: App M:A.Added ", with[1], StringComparison.Ordinal);
        Assert.StartsWith("added: App M:A.AlsoAdded ", with[2], StringComparison.Ordinal);
        Assert.StartsWith("paid: ", with[3], StringComparison.Ordinal);
    }

    [Fact]
    public void Write_AnEmptyReportIsOnlyTheCountsLine()
    {
        string[] lines = Lines(Report());

        Assert.Equal(["counts: added=0 would_add=0 regressed=0 reduced=0 paid=0 paid_not_applicable=0 not_measured=0"], lines);
    }

    [Fact]
    public void Write_TheCountsAreTheNumberOfRowsPerSection()
    {
        DebtReport report = Report(
            wouldAdd: [Over("M:A.One", 31), Over("M:A.Two", 32), Over("M:A.Three", 33)],
            paid: [Over("M:A.Paid", 4, recorded: 40), Over("M:A.AlsoPaid", 5, recorded: 40)]);

        string[] lines = Lines(report);

        Assert.Equal("counts: added=0 would_add=3 regressed=0 reduced=0 paid=2 paid_not_applicable=0 not_measured=0", lines[^1]);
        Assert.Equal(3, lines.Count(l => l.StartsWith("would add:", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(l => l.StartsWith("paid:", StringComparison.Ordinal)));
    }
}
