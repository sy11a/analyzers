using System.Globalization;
using System.Text;

namespace Sy11a.Test.Cli;

// The tier note of a run with `--tiers` (#1079): the tiers that ran, with
// the number of selected projects of each, and the tiers that were
// skipped, with the number of selected projects they held. The note is
// report only: it never changes the exit code, the status or the SARIF.
//
// The counts are the counts of the SELECTION, not of the runs: the filter
// runs at the run step, so the selection is what the tiers split.
internal static class TierRunReport
{
    // The note of a filtered run: the tiers that ran and the tiers that
    // were skipped, each with the number of selected projects it held.
    // Empty when every tier runs: such a run says nothing about tiers.
    public static string Build(TestTierFilter filter, IReadOnlyList<TestProject> testProjects)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(testProjects);

        List<string> ran = [];
        List<string> skipped = [];
        foreach (string tier in TestTierFilter.ValidTiers)
        {
            string row = $"{tier} ({CountOf(testProjects, tier)})";
            if (filter.Runs(tier))
            {
                ran.Add(row);
            }
            else
            {
                skipped.Add(row);
            }
        }

        StringBuilder sb = new();
        _ = sb.AppendLine();
        _ = sb.AppendLine("## Test tiers (report only)");
        _ = sb.AppendLine();
        _ = sb.AppendLine("- ran: " + string.Join(", ", ran));
        _ = sb.AppendLine("- skipped: " + string.Join(", ", skipped));
        return sb.ToString();
    }

    // The number of selected projects of this tier.
    private static string CountOf(IReadOnlyList<TestProject> testProjects, string tier)
    {
        int count = testProjects.Count(project => string.Equals(project.Tier.Tier, tier, StringComparison.Ordinal));
        return count.ToString(CultureInfo.InvariantCulture) + " project(s)";
    }
}
