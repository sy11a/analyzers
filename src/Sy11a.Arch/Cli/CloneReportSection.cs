using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The Markdown for the report-only sections about duplicates (spec R-011, R-041, R-042):
//
//   --full:    all Type 1/2 clones, old ones included, sorted by tokens descending, the
//              first JscpdPolicy.ReportedCloneLimit, with "N more".
//   --affected (alongside SYA1201 findings): Type 3 advisory clones that touch changed
//              lines, listed with both sides; and the structural candidates of D21, with
//              their Jaccard similarity score.
//
// Both sections are report only: they never change the run's status, exit code, or SARIF.
// The numbers use the invariant culture so a comma-decimal machine still prints `0.42`.
// The `## Report only (does not fail the gate)` heading is shared with the arch sections
// (ArchReportSections emits it first); this builder only appends `###` sections.
internal static class CloneReportSection
{
    public static string RenderFull(IReadOnlyList<CloneRow> clones)
    {
        ArgumentNullException.ThrowIfNull(clones);

        StringBuilder sb = new();
        AppendFullTable(sb, clones);
        return sb.ToString();
    }

    public static string RenderAffected(
        IReadOnlyList<CloneRow> advisory,
        IReadOnlyList<StructuralCandidate> structuralCandidates)
    {
        ArgumentNullException.ThrowIfNull(advisory);
        ArgumentNullException.ThrowIfNull(structuralCandidates);

        StringBuilder sb = new();
        AppendAdvisoryTable(sb, advisory);
        AppendStructuralTable(sb, structuralCandidates);
        return sb.ToString();
    }

    // The full-mode clone list: Type 1/2 only, sorted by tokens descending, the first
    // `JscpdPolicy.ReportedCloneLimit`, with a "N more" footer.
    private static void AppendFullTable(StringBuilder sb, IReadOnlyList<CloneRow> clones)
    {
        MarkdownTable.AppendSectionHeading(
            sb,
            "Duplicates (Type 1/2, full repository)",
            "Sorted by tokens descending; only the largest are listed. New clones in changed lines are reported as `SYA1201` findings in `--affected`; here, every Type 1/2 clone of the repository is shown.");

        MarkdownTable.RenderTable(
            sb,
            clones,
            "No Type 1/2 clones.",
            "| Kind | Tokens | Lines | First | Second |",
            "|---|---|---|---|---|",
            static clone => CloneCells(
                ClonePass.DisplayGateKind(clone.Kind),
                clone.Tokens,
                clone.Lines,
                clone.FirstRelative,
                clone.FirstStart,
                clone.FirstEnd,
                clone.SecondRelative,
                clone.SecondStart,
                clone.SecondEnd),
            limit: JscpdPolicy.ReportedCloneLimit,
            extraTrimmed: 0);
    }

    // The Type 3 advisory list: clones jscpd reports with kind `similar` or `gap` (R-042) that
    // touch changed lines. The Opus review prompt reads them as text, never as a finding.
    private static void AppendAdvisoryTable(StringBuilder sb, IReadOnlyList<CloneRow> clones)
    {
        MarkdownTable.AppendSectionHeading(
            sb,
            "Advisory: Type 3 clones in changed lines",
            "Near-duplicates (a few lines differ) that touch changed lines. For review; never a finding.");

        MarkdownTable.RenderTable(
            sb,
            clones,
            "No Type 3 clones in changed lines.",
            "| Kind | Tokens | Lines | First | Second |",
            "|---|---|---|---|---|",
            static clone => CloneCells(
                clone.Kind,
                clone.Tokens,
                clone.Lines,
                clone.FirstRelative,
                clone.FirstStart,
                clone.FirstEnd,
                clone.SecondRelative,
                clone.SecondStart,
                clone.SecondEnd),
            extraTrimmed: 0);
    }

    // One row layout: kind (Type 1/2 if the raw jscpd kind was provided), tokens, lines,
    // first side, second side. Centralised so the two renderers above do not duplicate
    // the column order or the side formatting.
    private static string[] CloneCells(
        string kind,
        int tokens,
        int lines,
        string firstRelative,
        int firstStart,
        int firstEnd,
        string secondRelative,
        int secondStart,
        int secondEnd)
    {
        return
        [
            kind,
            tokens.ToString(CultureInfo.InvariantCulture),
            lines.ToString(CultureInfo.InvariantCulture),
            FormatSide(firstRelative, firstStart, firstEnd),
            FormatSide(secondRelative, secondStart, secondEnd),
        ];
    }

    // The structural candidates of D21: types that share a base type (not `object`) or at
    // least one interface, whose member-name Jaccard similarity is >= the policy threshold.
    // The walk is over types declared in or changed by the change set, then every other type
    // of the solution. Listed with the score; never a finding.
    private static void AppendStructuralTable(StringBuilder sb, IReadOnlyList<StructuralCandidate> candidates)
    {
        MarkdownTable.AppendSectionHeading(
            sb,
            "Advisory: structural candidates",
            "Types sharing a base type (other than `object`) or an interface with a changed type, whose member-name Jaccard similarity is >= " + JscpdPolicy.StructuralSimilarityThreshold.ToString("0.00", CultureInfo.InvariantCulture) + ". For review; never a finding.");

        MarkdownTable.RenderTable(
            sb,
            candidates,
            "No candidates above the threshold.",
            "| Score | First | Second |",
            "|---|---|---|",
            static candidate =>
            [
                candidate.Score.ToString("0.000", CultureInfo.InvariantCulture),
                $"{MarkdownTable.EscapeCell(candidate.RootDisplay)} ({MarkdownTable.EscapeCell(candidate.RootRelative)})",
                $"{MarkdownTable.EscapeCell(candidate.OtherDisplay)} ({MarkdownTable.EscapeCell(candidate.OtherRelative)})",
            ],
            extraTrimmed: 0);
    }

    private static string FormatSide(string path, int start, int end)
    {
        string escaped = MarkdownTable.EscapeCell(path);
        if (end > start)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{escaped}:{start}-{end}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{escaped}:{start}");
    }
}

