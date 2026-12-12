using System.Globalization;
using System.Text;

namespace Sy11a.Arch.Cli;

// Prints the `debt` report to stdout in the case 0004 R-067 order:
// `added` (with the prominent header for --add-new), then `would
// add`, `regressed`, `reduced`, `paid`, `paid (not applicable)` and
// `not measured`. One line per row, then a counts line. Empty
// sections are skipped, so the report shrinks to just the
// categories the run actually filled. The report is the operator's
// review surface: the kind tag is first, then the entry identity,
// then the value / threshold / recorded / new tail the merge
// filled in.
internal static class DebtReportWriter
{
    public static void Write(DebtReport report, TextWriter output)
    {
        if (report.Added.Count > 0)
        {
            output.WriteLine("ADDED DEBT (review each entry):");
            WriteRows("added", report.Added, output);
        }

        if (report.WouldAdd.Count > 0)
        {
            WriteRows("would add", report.WouldAdd, output);
        }

        if (report.Regressed.Count > 0)
        {
            WriteRows("regressed", report.Regressed, output);
        }

        if (report.Reduced.Count > 0)
        {
            WriteRows("reduced", report.Reduced, output);
        }

        if (report.Paid.Count > 0)
        {
            WriteRows("paid", report.Paid, output);
        }

        if (report.PaidNotApplicable.Count > 0)
        {
            WriteRows("paid (not applicable)", report.PaidNotApplicable, output);
        }

        if (report.NotMeasured.Count > 0)
        {
            WriteRows("not measured", report.NotMeasured, output);
        }

        output.WriteLine(CountsLine(report));
    }

    private static void WriteRows(string label, IReadOnlyList<DebtReportRow> rows, TextWriter output)
    {
        foreach (DebtReportRow row in rows)
        {
            string tail = FormatTail(row);
            output.WriteLine($"{label}: {row.Project} {row.Symbol} {row.Metric} {tail}");
        }
    }

    private static string FormatTail(DebtReportRow row)
    {
        if (row.New is not null)
        {
            int old = row.Recorded!.Value;
            int @new = row.New.Value;
            int threshold = row.Threshold!.Value;
            return $"{old.ToString(CultureInfo.InvariantCulture)}->{@new.ToString(CultureInfo.InvariantCulture)} (threshold={threshold.ToString(CultureInfo.InvariantCulture)})";
        }

        if (row.Value is null && row.Threshold is null)
        {
            return row.Recorded!.Value.ToString(CultureInfo.InvariantCulture);
        }

        StringBuilder builder = new();
        _ = builder.Append("value=").Append(row.Value!.Value.ToString(CultureInfo.InvariantCulture));
        _ = builder.Append(" threshold=").Append(row.Threshold!.Value.ToString(CultureInfo.InvariantCulture));
        if (row.Recorded is not null)
        {
            _ = builder.Append(" debt=").Append(row.Recorded.Value.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static string CountsLine(DebtReport report)
        => $"counts: added={report.Added.Count} would_add={report.WouldAdd.Count} regressed={report.Regressed.Count} reduced={report.Reduced.Count} paid={report.Paid.Count} paid_not_applicable={report.PaidNotApplicable.Count} not_measured={report.NotMeasured.Count}";
}