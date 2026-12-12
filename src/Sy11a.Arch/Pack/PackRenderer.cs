using System.Text;

namespace Sy11a.Arch.Pack;

// The cut engine (case 0005 R-002). Renders a `PackDocument` to Markdown
// with an optional token budget: sections appear in priority order,
// items fill the budget in order, and the first item that does not fit
// is cut, along with every item that follows it across every later
// section ("cut from the end", no back-filling). Cut items are listed
// once per section under a trailing `## Cut` heading, OUTSIDE the
// budget.
//
// A section heading is only rendered when at least one of its items
// is kept; the heading's own tokens count. The header line is always
// written and does not count. `budgetTokens: null` means no budget.
//
// Token cost is computed on the exact text that ends up in the output:
// the heading text already has its trailing `\n`, every kept item has
// its trailing `\n` (added if not already present). Under-counting
// would let a kept item push the rendered body past the budget.
//
// Line endings: `\n` only, output ends with exactly one `\n`, no
// trailing spaces, no empty lines.
internal static class PackRenderer
{
    private const int CutNamesPerLine = 3;

    public static string Render(PackDocument document, int? budgetTokens)
    {
        ArgumentNullException.ThrowIfNull(document);

        SectionOutcome[] outcomes = Decide(document, budgetTokens);
        StringBuilder sb = new();
        AppendHeader(sb, document.Header);
        AppendKeptSections(sb, outcomes);
        AppendCutSection(sb, outcomes);

        if (sb.Length is 0 || sb[^1] is not '\n')
        {
            _ = sb.Append('\n');
        }

        return sb.ToString();
    }

    private static void AppendHeader(StringBuilder sb, string header)
    {
        _ = sb.Append(header);
        if (sb.Length > 0 && sb[^1] is '\n')
        {
            return;
        }

        _ = sb.Append('\n');
    }

    private static void AppendKeptSections(StringBuilder sb, SectionOutcome[] outcomes)
    {
        foreach (SectionOutcome outcome in outcomes)
        {
            if (outcome.KeptCount is 0)
            {
                continue;
            }

            _ = sb.Append(outcome.HeadingText);
            foreach (string keptText in outcome.KeptTexts)
            {
                _ = sb.Append(keptText);
            }
        }
    }

    private static void AppendCutSection(StringBuilder sb, SectionOutcome[] outcomes)
    {
        bool first = true;
        foreach (SectionOutcome outcome in outcomes)
        {
            if (outcome.CutCount is 0)
            {
                continue;
            }

            if (first)
            {
                _ = sb.Append("## Cut\n");
                first = false;
            }

            _ = sb.Append(FormatCutLine(outcome));
        }
    }

    // Builds the `- <title>: <count> (<first names>)` line for a section's
    // cut summary; the trailing `, ...` is appended when the section lost
    // more than `CutNamesPerLine` items. Names are unique per section
    // (the section builders ensure it), so the count and the number of
    // names always agree. The number is invariant-culture so the output
    // is locale-independent (case 0005 R-002 item 4).
    private static string FormatCutLine(SectionOutcome outcome)
    {
        int total = outcome.CutCount;
        string totalText = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<string> first = outcome.FirstCutNames(CutNamesPerLine);
        string names = string.Join(", ", first);
        string more = first.Count < total ? ", ..." : string.Empty;
        return "- " + outcome.Title + ": " + totalText + " (" + names + more + ")\n";
    }

    private static SectionOutcome[] Decide(PackDocument document, int? budgetTokens)
    {
        int remaining = budgetTokens ?? int.MaxValue;
        SectionOutcome[] outcomes = BuildOutcomes(document);

        bool cutting = false;
        for (int s = 0; s < document.Sections.Count; s++)
        {
            DecideForSection(document.Sections[s], outcomes[s], ref remaining, ref cutting);
        }

        return outcomes;
    }

    private static SectionOutcome[] BuildOutcomes(PackDocument document)
    {
        SectionOutcome[] outcomes = new SectionOutcome[document.Sections.Count];
        for (int i = 0; i < document.Sections.Count; i++)
        {
            outcomes[i] = new SectionOutcome(
                document.Sections[i].Title,
                "## " + document.Sections[i].Title + "\n");
        }

        return outcomes;
    }

    private static void DecideForSection(
        PackSection section,
        SectionOutcome outcome,
        ref int remaining,
        ref bool cutting)
    {
        bool firstInSection = true;
        foreach (PackItem item in section.Items)
        {
            if (cutting)
            {
                outcome.CutNames.Add(item.Name);
                continue;
            }

            int headingCost = firstInSection ? PackTokenCounter.EstimateTokens(outcome.HeadingText) : 0;
            string itemRendered = EnsureTrailingNewline(item.Text);
            int itemCost = PackTokenCounter.EstimateTokens(itemRendered);

            if (headingCost + itemCost > remaining)
            {
                outcome.CutNames.Add(item.Name);
                cutting = true;
                continue;
            }

            outcome.KeptTexts.Add(itemRendered);
            outcome.KeptCount++;
            remaining -= headingCost + itemCost;
            firstInSection = false;
        }
    }

    private static string EnsureTrailingNewline(string text)
    {
        if (text.Length is 0 || text[^1] is '\n')
        {
            return text;
        }

        return text + '\n';
    }

    private sealed class SectionOutcome(string title, string headingText)
    {
        public string Title { get; } = title;

        public string HeadingText { get; } = headingText;

        public List<string> KeptTexts { get; } = [];

        public int KeptCount { get; set; }

        public List<string> CutNames { get; } = [];

        public int CutCount => CutNames.Count;

        // Names are unique per section (set by the section builders), so a
        // plain prefix read is enough; the count and the number of names
        // always agree. The list is sorted ordinally so the Cut block is
        // stable across runs.
        public List<string> FirstCutNames(int max)
        {
            int take = Math.Min(max, CutNames.Count);
            List<string> result = [with(take)];
            for (int i = 0; i < take; i++)
            {
                result.Add(CutNames[i]);
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }
    }
}
