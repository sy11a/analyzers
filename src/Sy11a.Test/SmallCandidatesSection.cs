using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Test;

// The Markdown the tool appends after MarkdownReport.Render for the
// "Small candidates" report-only signal (R-086, R-022 cumulative). Counts
// test classes whose whole semantic walk uses no symbol from the small
// tier's banned list (SmallCandidateFinder.Scan); the table row count
// comes from `scan.Candidates`. Starts with a blank line so it can be
// appended after ReportSections without merging into its last line; ends
// with a newline, like ReportSections. Numbers use the invariant culture,
// so a machine with a comma decimal separator still prints `7.5%`. A `|`
// in a cell is escaped as `\|`.
internal static class SmallCandidatesSection
{
    public static string Render(IReadOnlyList<SmallCandidateProject> projects, IReadOnlyList<string> notAnalysed)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(notAnalysed);

        StringBuilder sb = new();
        _ = sb.AppendLine();
        _ = sb.AppendLine("## Small candidates (report only)");

        int testClassCount = 0;
        int candidateCount = 0;
        foreach (SmallCandidateProject project in projects)
        {
            testClassCount += project.Scan.TestClassCount;
            candidateCount += project.Scan.Candidates.Count;
        }

        if (testClassCount is 0)
        {
            _ = sb.AppendLine("No test class in a medium or large test project of this run.");
            return AppendNotAnalysed(sb, notAnalysed);
        }

        _ = sb.Append(CultureInfo.InvariantCulture, $"Test classes in the medium and large test projects of this run that use no symbol from the small tier's banned list, counting their own helpers: {candidateCount.ToString(CultureInfo.InvariantCulture)} of {testClassCount.ToString(CultureInfo.InvariantCulture)} ({(candidateCount * 100.0 / testClassCount).ToString("0.0", CultureInfo.InvariantCulture)}%).");
        _ = sb.AppendLine();

        if (candidateCount is 0)
        {
            return AppendNotAnalysed(sb, notAnalysed);
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("| Class | Project | Tier | Tests |");
        _ = sb.AppendLine("|---|---|---|---|");
        foreach (SmallRow row in BuildSortedRows(projects))
        {
            AppendRow(sb, row);
        }

        return AppendNotAnalysed(sb, notAnalysed);
    }

    private static List<SmallRow> BuildSortedRows(IReadOnlyList<SmallCandidateProject> projects)
    {
        List<SmallRow> rows = [];
        foreach (SmallCandidateProject project in projects)
        {
            foreach (SmallCandidate candidate in project.Scan.Candidates)
            {
                rows.Add(new SmallRow(project.ProjectPath, project.Tier, candidate));
            }
        }

        rows.Sort(static (a, b) =>
        {
            int byPath = string.CompareOrdinal(a.ProjectPath, b.ProjectPath);
            return byPath is 0 ? string.CompareOrdinal(a.Candidate.ClassName, b.Candidate.ClassName) : byPath;
        });

        return rows;
    }

    private static void AppendRow(StringBuilder sb, SmallRow row)
    {
        MarkdownTable.AppendRow(
            sb,
            MarkdownTable.EscapeCell(row.Candidate.ClassName),
            MarkdownTable.EscapeCell(row.ProjectPath),
            MarkdownTable.EscapeCell(row.Tier),
            row.Candidate.TestCount.ToString(CultureInfo.InvariantCulture));
    }

    private static string AppendNotAnalysed(StringBuilder sb, IReadOnlyList<string> notAnalysed)
    {
        if (notAnalysed.Count is 0)
        {
            return sb.ToString();
        }

        List<string> sorted = [.. notAnalysed];
        sorted.Sort(StringComparer.Ordinal);
        for (int i = 0; i < sorted.Count; i++)
        {
            sorted[i] = ShownText.Clean(sorted[i]);
        }

        _ = sb.AppendLine();
        _ = sb.AppendFormat(CultureInfo.InvariantCulture, "Not analysed (no compiler evidence): {0}", string.Join(", ", sorted));
        _ = sb.AppendLine();
        return sb.ToString();
    }

    private readonly record struct SmallRow(string ProjectPath, string Tier, SmallCandidate Candidate);
}
