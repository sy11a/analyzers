using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The Markdown that `sy11a-arch check` appends after `MarkdownReport.Render`
// (case 0004 R-011, R-031, R-056, plan Shape 8). All of it is report only;
// nothing here changes the run's status, exit code, or SARIF.
//
// Modes:
//   - `--full`: the module diagram (under a ```mermaid block), the debt
//     list, the Ca/Ce/I/A/D tables (projects, then modules), LCOM4, and
//     change coupling.
//   - `--affected`: Ca/Ce/I/A/D and LCOM4 for the affected projects only
//     (rows of other units dropped; module rows are not shown), and change
//     coupling as in the brief. No diagram.
//
// When the run ended with exit 2, no sections (the caller passes an empty
// string). Numbers use the invariant culture (a comma-decimal machine
// still prints `12.34`). A `|` in a cell is escaped as `\|` to keep tables
// parseable.
internal static class ArchReportSections
{
    public static string RenderFull(
        string? moduleDiagram,
        IReadOnlyList<DebtEntry> debt,
        UseBasedMetrics.Report metrics,
        IReadOnlyList<Lcom4Calculator.TypeResult> lcom4,
        int lcom4Trimmed,
        CouplingReport coupling,
        bool couplingGitUnavailable,
        bool notesHeadingAlreadyEmitted)
    {
        StringBuilder sb = new();
        AppendHeading(sb, notesHeadingAlreadyEmitted);
        AppendDiagram(sb, moduleDiagram);
        AppendDebt(sb, debt);
        AppendProjectsTable(sb, metrics.Projects);
        AppendModulesTable(sb, metrics.Modules);
        AppendLcom4(sb, lcom4, lcom4Trimmed);
        AppendChangeCoupling(sb, coupling, couplingGitUnavailable);
        return sb.ToString();
    }

    public static string RenderAffected(
        UseBasedMetrics.Report affectedMetrics,
        IReadOnlyList<Lcom4Calculator.TypeResult> lcom4,
        int lcom4Trimmed,
        CouplingReport coupling,
        bool couplingGitUnavailable,
        bool notesHeadingAlreadyEmitted)
    {
        StringBuilder sb = new();
        AppendHeading(sb, notesHeadingAlreadyEmitted);
        AppendProjectsTable(sb, affectedMetrics.Projects);
        AppendLcom4(sb, lcom4, lcom4Trimmed);
        AppendChangeCoupling(sb, coupling, couplingGitUnavailable);
        return sb.ToString();
    }

    private static void AppendHeading(StringBuilder sb, bool notesHeadingAlreadyEmitted)
    {
        // MarkdownReport.Render writes `## Report only (does not fail the
        // gate)` for note-level findings (SY-LOAD-WARN) before this Markdown
        // is appended. When it did, our new sections share that heading so
        // the report has one heading, not two.
        _ = sb.AppendLine();
        if (notesHeadingAlreadyEmitted)
        {
            return;
        }

        _ = sb.AppendLine("## Report only (does not fail the gate)");
    }

    private static void AppendDiagram(StringBuilder sb, string? diagram)
    {
        if (string.IsNullOrEmpty(diagram))
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("### Module diagram (Mermaid)");
        _ = sb.AppendLine("```mermaid");
        _ = sb.Append(diagram);
        _ = sb.AppendLine("```");
    }

    // Manifest text is shown through ShownText, so a value cannot break the line (#763).
    private static void AppendDebt(StringBuilder sb, IReadOnlyList<DebtEntry> entries)
    {
        _ = sb.AppendLine();
        _ = sb.AppendLine("### Debt edges");
        if (entries.Count is 0)
        {
            _ = sb.AppendLine("No debt edges declared in the manifest.");
            return;
        }

        foreach (DebtEntry entry in entries)
        {
            string reason = string.IsNullOrEmpty(entry.Reason) ? "(no reason given)" : entry.Reason;
            string status = entry.StillOccurs ? "(still occurs)" : "(stale, SYA1103)";
            _ = sb.AppendLine(CultureInfo.InvariantCulture, $"- {ShownText.Clean(entry.From)} -> {ShownText.Clean(entry.Target)}: {ShownText.Of(reason)} {status}");
        }
    }

    private static void AppendProjectsTable(StringBuilder sb, IReadOnlyList<UseBasedMetrics.Row> rows)
    {
        RenderMetricTable(
            sb,
            rows,
            heading: "Ca / Ce / I / A / D by project",
            description: "Ca = own types in other units that use a type in this unit; Ce = own types in other units that types in this unit use. BCL and package types do not count. Own = declared in a non-test project of the solution; the same definition of an own type as the SYA rules.",
            emptyMessage: "No project rows.",
            headerCells: "| Project | Types | Abstract | Ca | Ce | I | A | D |");
    }

    private static void AppendModulesTable(StringBuilder sb, IReadOnlyList<UseBasedMetrics.Row> rows)
    {
        RenderMetricTable(
            sb,
            rows,
            heading: "Ca / Ce / I / A / D by manifest module",
            description: "A type belongs to a module when the module's patterns match its namespace; types matching no module are not in any module row.",
            emptyMessage: "No module rows.",
            headerCells: "| Module | Types | Abstract | Ca | Ce | I | A | D |");
    }

    // Shared body of `AppendProjectsTable` / `AppendModulesTable`: heading + table. Both
    // callers differ only in their heading strings; the separator and the per-row column
    // extractor are pinned here. Centralised so the two callers do not duplicate the
    // `MarkdownTable.RenderTable` shape with the same column count.
    private static void RenderMetricTable(
        StringBuilder sb,
        IReadOnlyList<UseBasedMetrics.Row> rows,
        string heading,
        string description,
        string emptyMessage,
        string headerCells)
    {
        MarkdownTable.AppendSectionHeading(sb, heading, description);
        MarkdownTable.RenderTable(
            sb,
            rows,
            emptyMessage,
            headerCells,
            "|---|---|---|---|---|---|---|---|",
            static row => MetricRowCells(row),
            extraTrimmed: 0);
    }

    // One row shape for both the project and module metric tables: the eight columns the
    // SYA summary lines up. Centralised so the table body does not duplicate the column
    // order or the formatting.
    private static string[] MetricRowCells(UseBasedMetrics.Row row)
    {
        return
        [
            MarkdownTable.EscapeCell(row.Unit),
            row.NamedTypes.ToString(CultureInfo.InvariantCulture),
            row.AbstractTypes.ToString(CultureInfo.InvariantCulture),
            row.Ca.ToString(CultureInfo.InvariantCulture),
            row.Ce.ToString(CultureInfo.InvariantCulture),
            FormatDouble(row.Instability),
            FormatDouble(row.Abstractness),
            FormatDouble(row.Distance),
        ];
    }

    private static void AppendLcom4(StringBuilder sb, IReadOnlyList<Lcom4Calculator.TypeResult> results, int trimmed)
    {
        MarkdownTable.AppendSectionHeading(
            sb,
            "LCOM4",
            "Connected components of methods and fields per class, struct or record in non-generated code. Higher values indicate the type holds several independent concepts.");

        // `RenderTable` writes the empty message only when both the list and the upstream
        // trimmed count are zero — a list of zero items with zero trimmed upstream is
        // "nothing to show", matching the report's "no LCOM4 > 1 reported" semantics.
        // The list is already cut upstream (LCOM4 keeps the top 20), so `trimmed` is
        // passed as the upstream extra trim count and the footer reports it as-is.
        MarkdownTable.RenderTable(
            sb,
            results,
            "No LCOM4 > 1 reported.",
            "| Type | LCOM4 | Methods | Fields |",
            "|---|---|---|---|",
            static result =>
            [
                MarkdownTable.EscapeCell(result.FullName),
                result.Lcom4.ToString(CultureInfo.InvariantCulture),
                result.Methods.ToString(CultureInfo.InvariantCulture),
                result.Fields.ToString(CultureInfo.InvariantCulture),
            ],
            extraTrimmed: trimmed);
    }

    private static void AppendChangeCoupling(StringBuilder sb, CouplingReport report, bool gitUnavailable)
    {
        _ = sb.AppendLine();
        _ = sb.AppendLine("### Change coupling (code-maat)");
        if (gitUnavailable)
        {
            _ = sb.AppendLine("No git repository or git history unavailable; change coupling skipped.");
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("`min revisions 5, min shared revisions 5, min coupling 30%, max coupling 100%, max changeset size 30`. Renames are not followed. A commit touching more than 30 files is skipped entirely.");
        MarkdownTable.RenderTable(
            sb,
            report.Pairs,
            "No pairs above the thresholds.",
            "| A | B | Degree | Shared | revs(A) | revs(B) |",
            "|---|---|---|---|---|---|",
            static pair =>
            [
                MarkdownTable.EscapeCell(pair.PathA),
                MarkdownTable.EscapeCell(pair.PathB),
                pair.Degree.ToString(CultureInfo.InvariantCulture) + "%",
                pair.Shared.ToString(CultureInfo.InvariantCulture),
                pair.RevsA.ToString(CultureInfo.InvariantCulture),
                pair.RevsB.ToString(CultureInfo.InvariantCulture),
            ],
            extraTrimmed: report.Trimmed);
    }

    private static string FormatDouble(double? value) => value?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-";
}
