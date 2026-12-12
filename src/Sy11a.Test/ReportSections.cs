using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Test;

// The Markdown the tool appends to the console report after the run: the test
// pyramid (R-085), the small-candidates list (R-086), the project-runs wall
// time (R-074) and the slowest tests (R-087). All sections are report only;
// they never change the exit code, the status or the SARIF. The output starts
// with a blank line so it can be appended after MarkdownReport.Render
// without merging into its last line. The small-candidates string is inserted
// verbatim between the pyramid and the project-runs section (R-086, "next to
// the pyramid"); it already starts with its own blank line, so an empty
// string leaves the layout unchanged. Numbers use the invariant culture, so a
// machine with a comma decimal separator still prints `12.34 s` and `4.1%`.
// A `|` in a cell is escaped as `\|`.
//
// R-074, #409: each project run's wall time is shown next to its tier limit —
// not each test's duration. A whole run that hit the limit would otherwise
// show every test under the limit too, which reads as headroom that is not
// there. Project runs are therefore slowest first; slowest tests show
// duration only.
internal static class ReportSections
{
    public static string Render(
        TestPyramid pyramid,
        IReadOnlyList<ProjectRunRow> projectRuns,
        IReadOnlyList<TimedTest> slowest,
        string mode,
        int projectCount,
        string smallCandidatesSection,
        TimeSpan? wallTime = null)
    {
        ArgumentNullException.ThrowIfNull(pyramid);
        ArgumentNullException.ThrowIfNull(projectRuns);
        ArgumentNullException.ThrowIfNull(slowest);
        ArgumentNullException.ThrowIfNull(mode);

        StringBuilder sb = new();
        _ = sb.AppendLine();
        _ = sb.AppendLine("## Test pyramid (report only)");
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"Scope: the {projectCount} test project(s) this {mode} run executed.");
        _ = sb.AppendLine();
        _ = sb.AppendLine("| Tier | Tests | Share | Target |");
        _ = sb.AppendLine("|---|---|---|---|");
        AppendTier(sb, pyramid.Small);
        AppendTier(sb, pyramid.Medium);
        AppendTier(sb, pyramid.Large);
        _ = sb.Append(smallCandidatesSection);
        _ = sb.AppendLine();
        AppendProjectRuns(sb, projectRuns, wallTime);
        _ = sb.AppendLine();
        _ = sb.AppendLine("## Slowest tests (report only)");
        _ = sb.AppendLine();
        AppendSlowest(sb, slowest);
        return sb.ToString();
    }

    // R-074, #409: one row per project run, slowest first (the builder sorts it),
    // with the run's wall time and its share of the tier limit. "-" stands in
    // when the tier limit is unknown (0 minutes). The wall time of the whole
    // run stands above the table: with a pool of projects at once it is
    // less than the sum of the rows.
    private static void AppendProjectRuns(StringBuilder sb, IReadOnlyList<ProjectRunRow> projectRuns, TimeSpan? wallTime)
    {
        _ = sb.AppendLine("## Project runs (report only)");
        _ = sb.AppendLine();
        if (wallTime is TimeSpan wall)
        {
            _ = sb.AppendLine(CultureInfo.InvariantCulture, $"Wall time of the run: {wall.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture)} s.");
            _ = sb.AppendLine();
        }

        _ = sb.AppendLine("| Project | Tier | Run time | Share of tier limit |");
        _ = sb.AppendLine("|---|---|---|---|");
        foreach (ProjectRunRow run in projectRuns)
        {
            double seconds = run.Duration.TotalSeconds;
            string runTimeText = seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";
            double limitSeconds = run.TierTimeoutMinutes * 60.0;
            string shareText = limitSeconds > 0
                ? (seconds * 100.0 / limitSeconds).ToString("0.0", CultureInfo.InvariantCulture) + "%"
                : "-";
            MarkdownTable.AppendRow(
                sb,
                MarkdownTable.EscapeCell(run.ProjectPath),
                MarkdownTable.EscapeCell(run.Tier),
                runTimeText,
                shareText);
        }
    }

    private static void AppendSlowest(StringBuilder sb, IReadOnlyList<TimedTest> slowest)
    {
        if (slowest.Count is 0)
        {
            _ = sb.AppendLine("No test durations were recorded.");
            return;
        }

        _ = sb.AppendLine("| Test | Project | Tier | Duration |");
        _ = sb.AppendLine("|---|---|---|---|");
        foreach (TimedTest test in slowest)
        {
            if (test.Duration is not TimeSpan duration)
            {
                continue;
            }

            double seconds = duration.TotalSeconds;
            string durationText = seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";
            MarkdownTable.AppendRow(
                sb,
                MarkdownTable.EscapeCell(test.TestName),
                MarkdownTable.EscapeCell(test.ProjectPath),
                MarkdownTable.EscapeCell(test.Tier),
                durationText);
        }
    }

    private static void AppendTier(StringBuilder sb, TestPyramidTier tier)
    {
        string share = tier.Share is double value
            ? value.ToString("0.0", CultureInfo.InvariantCulture) + "%"
            : "-";
        string target = tier.TargetPercent.ToString(CultureInfo.InvariantCulture) + "%";
        MarkdownTable.AppendRow(
            sb,
            MarkdownTable.EscapeCell(tier.Name),
            tier.Count.ToString(CultureInfo.InvariantCulture),
            share,
            target);
    }
}
