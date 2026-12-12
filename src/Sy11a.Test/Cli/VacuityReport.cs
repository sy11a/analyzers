using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The report section of the vacuity step (#1120, R-103): `## Vacuity (base <sha7>)` with one table row per row
// that does not show the change (row, base outcome, verdict) and a count of the rows that do. Report text only;
// the findings carry the verdicts into the SARIF and the exit code.
internal static class VacuityReport
{
    private const int ShortShaLength = 7;
    private const int MaxRows = 100;

    public static string Render(string baseSha, IReadOnlyList<VacuityVerdict> verdicts, bool largeTierSkipped, IReadOnlyList<string> skippedProjects)
    {
        ArgumentNullException.ThrowIfNull(baseSha);
        ArgumentNullException.ThrowIfNull(verdicts);
        ArgumentNullException.ThrowIfNull(skippedProjects);

        string shortSha = baseSha.Length > ShortShaLength ? baseSha[..ShortShaLength] : baseSha;
        StringBuilder text = new();
        _ = text.AppendLine();
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"## Vacuity (base {shortSha})");
        _ = text.AppendLine();
        if (verdicts.Count is 0 && skippedProjects.Count is 0)
        {
            _ = text.AppendLine("No new or changed test rows in the affected small and medium test projects.");
        }
        else if (verdicts.Count > 0)
        {
            AppendTable(text, verdicts);
        }

        if (skippedProjects.Count > 0)
        {
            _ = text.AppendLine().AppendLine(CultureInfo.InvariantCulture,
                $"Not checked for vacuity, the run did not select these test projects (--tiers or selection): {string.Join(", ", skippedProjects)}.");
        }

        if (largeTierSkipped)
        {
            _ = text.AppendLine().AppendLine("Large-tier test projects are not checked for vacuity.");
        }

        return text.ToString();
    }

    private static void AppendTable(StringBuilder text, IReadOnlyList<VacuityVerdict> verdicts)
    {
        int shows = verdicts.Count(static v => v.Outcome is VacuityOutcome.Shows);
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"{verdicts.Count} row(s) checked, {shows} fail on the base as they should.");
        List<VacuityVerdict> others = [.. verdicts.Where(static v => v.Outcome is not VacuityOutcome.Shows)];
        if (others.Count is 0)
        {
            return;
        }

        _ = text.AppendLine();
        _ = text.AppendLine("| Row | Base outcome | Verdict |");
        _ = text.AppendLine("|---|---|---|");
        foreach (VacuityVerdict verdict in others.Take(MaxRows))
        {
            MarkdownTable.AppendRow(text, MarkdownTable.EscapeCell(verdict.Candidate.Key), OutcomeOf(verdict), VerdictOf(verdict));
        }

        if (others.Count <= MaxRows)
        {
            return;
        }

        _ = text.AppendLine(CultureInfo.InvariantCulture, $"{others.Count - MaxRows} more not shown.");
    }

    private static string OutcomeOf(VacuityVerdict verdict)
    {
        return verdict.Outcome switch
        {
            VacuityOutcome.Vacuous or VacuityOutcome.Pinned => "passes",
            VacuityOutcome.PinnedMarkerNotNeeded => "fails",
            _ => MarkdownTable.EscapeCell("not run: " + verdict.UnrunDetail),
        };
    }

    private static string VerdictOf(VacuityVerdict verdict)
    {
        return verdict.Outcome switch
        {
            VacuityOutcome.Vacuous => VacuityFindings.VacuousId,
            VacuityOutcome.Pinned => VacuityFindings.PinnedId,
            VacuityOutcome.PinnedMarkerNotNeeded => VacuityFindings.PinnedId + " (marker not needed)",
            VacuityOutcome.Unrun => VacuityFindings.UnrunId,
            _ => "shows the change",
        };
    }
}
