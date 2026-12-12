using System.Globalization;
using System.Text;

namespace Sy11a.Gate;

/// <summary>
/// The shared Markdown table helper of every report writer (#763): the cell
/// escaping, the row writer, the "N more" overflow footer, the section heading
/// and the bullet list. The cell values are passed pre-formatted (invariant
/// numbers, already escaped paths), so the helper does not depend on any row type.
/// </summary>
public static class MarkdownTable
{
    /// <summary>
    /// Sanitises a value for a Markdown table cell: the text is cleaned through
    /// <see cref="ShownText"/> (every character that could break the line becomes
    /// `?`), CR/LF become one space each, and a literal `|` is escaped as `\|` so
    /// it does not split the row.
    /// </summary>
    /// <param name="value">The value to put in the cell.</param>
    /// <returns>The cell text.</returns>
    public static string EscapeCell(string value) =>
        ShownText.Clean(value.Replace('\r', ' ').Replace('\n', ' ')).Replace("|", @"\|", StringComparison.Ordinal);

    /// <summary>
    /// Calculates how many of <paramref name="count"/> items a list cut at
    /// <paramref name="limit"/> shows; a null limit means no cut.
    /// </summary>
    /// <param name="count">The number of items in the list.</param>
    /// <param name="limit">The optional cut-off, or null for no cut.</param>
    /// <returns>The number of items to show.</returns>
    public static int ShownCount(int count, int? limit) =>
        limit is null ? count : Math.Min(limit.Value, count);

    /// <summary>
    /// Formats the values as invariant-culture decimal strings, preserving their order.
    /// </summary>
    /// <param name="values">The values to format.</param>
    /// <returns>The formatted values.</returns>
    public static string[] Numbers(params int[] values)
    {
        string[] formatted = new string[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            formatted[i] = values[i].ToString(CultureInfo.InvariantCulture);
        }

        return formatted;
    }

    /// <summary>
    /// Writes a single Markdown table row as `| a | b | c |` (one trailing pipe
    /// before the newline). The cells are joined with ` | `; the caller has
    /// already escaped and formatted each cell, so the helper is row-shape only.
    /// </summary>
    /// <param name="sb">The builder the row is appended to.</param>
    /// <param name="cells">The cells of the row.</param>
    public static void AppendRow(StringBuilder sb, params string[] cells)
    {
        _ = sb.Append("| ");
        for (int i = 0; i < cells.Length; i++)
        {
            if (i is not 0)
            {
                _ = sb.Append(" | ");
            }

            _ = sb.Append(cells[i]);
        }

        _ = sb.AppendLine(" |");
    }

    /// <summary>
    /// The "N more" footer line appended after a truncated list. Writes nothing
    /// when the list was not truncated.
    /// </summary>
    /// <param name="sb">The builder the footer is appended to.</param>
    /// <param name="remaining">The number of items that were not shown.</param>
    public static void AppendRemainingFooter(StringBuilder sb, int remaining)
    {
        if (remaining <= 0)
        {
            return;
        }

        _ = sb.Append(remaining.ToString(CultureInfo.InvariantCulture));
        _ = sb.AppendLine(" more");
    }

    /// <summary>
    /// Writes a section heading: a leading blank line, the `### Heading`, and
    /// the description line. Centralised so the callers do not duplicate the
    /// three-line preamble.
    /// </summary>
    /// <param name="sb">The builder the heading is appended to.</param>
    /// <param name="heading">The heading text.</param>
    /// <param name="description">The description line under the heading.</param>
    public static void AppendSectionHeading(StringBuilder sb, string heading, string description)
    {
        _ = sb.AppendLine();
        _ = sb.AppendLine("### " + heading);
        _ = sb.AppendLine(description);
    }

    /// <summary>
    /// Writes a bullet section: nothing when the list is empty, otherwise a blank
    /// line, the heading line as it was passed, and per item `- ` followed by the
    /// item, written as the start of a Markdown block through
    /// <see cref="ShownText.AppendMarkdownBlock"/>: the first line of the item
    /// cannot start a heading, a list, a quote or a fence, blank lines are
    /// dropped, the block starters of the later lines are escaped, and an item
    /// with no visible line is written as <c>(empty)</c>, so the bullet is never
    /// an empty list item. The `- ` prefix is written before the item, so the
    /// first line of the item continues the bullet.
    /// </summary>
    /// <param name="sb">The builder the section is appended to.</param>
    /// <param name="heading">The heading line, written as it was passed.</param>
    /// <param name="items">The items of the list.</param>
    public static void AppendBulletSection(StringBuilder sb, string heading, IReadOnlyList<string> items)
    {
        if (items.Count is 0)
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine(heading);
        foreach (string item in items)
        {
            _ = sb.Append("- ");
            ShownText.AppendMarkdownBlock(sb, item);
        }
    }

    /// <summary>
    /// The shared table-rendering block: an optional "nothing to show" branch, the
    /// column header row, the matching separator row, the body (one row per item),
    /// and an optional "N more" overflow footer. `limit` is an optional upper bound
    /// on how many rows are written; the footer then reports `items.Count - shown`.
    /// `extraTrimmed` is for callers whose list was already cut upstream (LCOM4,
    /// coupling); the footer reports `items.Count - shown + extraTrimmed` so the
    /// upstream cut is not lost. The empty message is written only when both
    /// `items.Count` is zero AND no items were trimmed upstream.
    /// </summary>
    /// <typeparam name="T">The type of the rows.</typeparam>
    /// <param name="sb">The builder the table is appended to.</param>
    /// <param name="items">The rows of the table.</param>
    /// <param name="emptyMessage">The line written when there is nothing to show.</param>
    /// <param name="headerCells">The header row.</param>
    /// <param name="separatorCells">The separator row.</param>
    /// <param name="rowExtractor">The cells of one row.</param>
    /// <param name="limit">The optional upper bound on the number of rows.</param>
    /// <param name="extraTrimmed">The number of rows the caller cut upstream.</param>
    public static void RenderTable<T>(
        StringBuilder sb,
        IReadOnlyList<T> items,
        string emptyMessage,
        string headerCells,
        string separatorCells,
        Func<T, string[]> rowExtractor,
        int? limit = null,
        int extraTrimmed = 0)
    {
        if (items.Count is 0 && extraTrimmed is 0)
        {
            _ = sb.AppendLine(emptyMessage);
            return;
        }

        _ = sb.AppendLine(headerCells);
        _ = sb.AppendLine(separatorCells);
        int shown = ShownCount(items.Count, limit);
        for (int i = 0; i < shown; i++)
        {
            AppendRow(sb, rowExtractor(items[i]));
        }

        AppendRemainingFooter(sb, items.Count - shown + extraTrimmed);
    }
}
