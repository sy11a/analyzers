using System.Globalization;
using System.Text;
using Sy11a.Gate;

namespace Sy11a.Test.Mutation;

// The Markdown report `sy11a-test mutate` writes to stdout (case 0002
// M4, R-090, R-091, R-093). Pure; sections with no content are
// skipped; the score is one decimal percent or "n/a" when null.
// Text taken from the repository (paths, mutator, project and module
// names, the base ref, notes) is cleaned with `ShownText`, so a newline,
// a control or a bidi character in it cannot forge a report line.
internal static class MutateMarkdownReport
{
    public static string Render(
        string head,
        string? baseSha,
        string? baseRef,
        IReadOnlyList<SelectedSurvivor> survivors,
        SurvivorCounts counts,
        IReadOnlyList<MutationRunSummary> runs,
        IReadOnlyList<MutationModuleScore> modules,
        IReadOnlyList<string> notes,
        IReadOnlyList<string> skippedLarge)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(survivors);
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(skippedLarge);

        StringBuilder builder = new();
        AppendIntro(builder, head, baseSha, baseRef, counts, survivors.Count);
        AppendSurvivorsSection(builder, survivors);
        AppendRunsSection(builder, runs);
        AppendModulesSection(builder, modules);
        AppendNotesSection(builder, notes);
        AppendSkippedLargeSection(builder, skippedLarge);
        return builder.ToString();
    }

    private static void AppendIntro(
        StringBuilder builder,
        string head,
        string? baseSha,
        string? baseRef,
        SurvivorCounts counts,
        int survivorCount)
    {
        _ = builder.AppendLine("## Mutation testing (report only)");

        string headShort = head.Length >= 12 ? head[..12] : head;
        if (baseSha is null || baseRef is null)
        {
            _ = builder.Append("Head ").Append(headShort).AppendLine(", no base.");
        }
        else
        {
            string baseShort = baseSha.Length >= 12 ? baseSha[..12] : baseSha;
            _ = builder.Append("Head ").Append(headShort).Append(", base ")
                .Append(ShownText.Clean(baseRef)).Append(" (").Append(baseShort).AppendLine(").");
        }

        _ = builder.Append("Survivors listed: ").Append(survivorCount)
            .Append(". Survived mutants: ").Append(counts.SurvivedMutants)
            .Append(" on ").Append(counts.SurvivedLines).Append(" lines")
            .Append("; dropped by the cap: ").Append(counts.DroppedByCap)
            .Append("; no fast test reaches: ").Append(counts.NoFastTest)
            .AppendLine(".");
    }

    private static void AppendSurvivorsSection(StringBuilder builder, IReadOnlyList<SelectedSurvivor> survivors)
    {
        _ = builder.AppendLine();
        _ = builder.AppendLine("### Survivors");
        if (survivors.Count is 0)
        {
            _ = builder.AppendLine("No survivors.");
            return;
        }

        _ = builder.AppendLine("| # | Location | Mutator | Original | Replacement | CC | Covering tests |");
        _ = builder.AppendLine("|---|---|---|---|---|---|---|");
        for (int i = 0; i < survivors.Count; i++)
        {
            SelectedSurvivor s = survivors[i];
            int number = i + 1;
            MarkdownTable.AppendRow(
                builder,
                number.ToString(CultureInfo.InvariantCulture),
                FormatLocation(s.File, s.StartLine),
                MarkdownTable.EscapeCell(s.Mutator),
                FormatCodeCell(s.OriginalText),
                FormatCodeCell(s.Replacement),
                s.MethodComplexity.ToString(CultureInfo.InvariantCulture),
                s.CoveringTests.Count.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void AppendRunsSection(StringBuilder builder, IReadOnlyList<MutationRunSummary> runs)
    {
        _ = builder.AppendLine();
        _ = builder.AppendLine("### Runs");
        _ = builder.AppendLine("| Test project | Production project | Tier | Mutants | Tested | Killed | Survived | No coverage | Timeout | Score |");
        _ = builder.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (MutationRunSummary run in runs)
        {
            MarkdownTable.AppendRow(
                builder,
                [
                    MarkdownTable.EscapeCell(run.TestProject),
                    MarkdownTable.EscapeCell(run.ProductionProject),
                    MarkdownTable.EscapeCell(run.Tier),
                    .. MarkdownTable.Numbers(run.Mutants, run.Tested, run.Killed, run.Survived, run.NoCoverage, run.Timeout),
                    FormatScore(run.Score),
                ]);
        }
    }

    private static void AppendModulesSection(StringBuilder builder, IReadOnlyList<MutationModuleScore> modules)
    {
        if (modules.Count is 0)
        {
            return;
        }

        _ = builder.AppendLine();
        _ = builder.AppendLine("### Modules");
        _ = builder.AppendLine("| Module | Mutants | Score |");
        _ = builder.AppendLine("|---|---|---|");
        foreach (MutationModuleScore module in modules)
        {
            MarkdownTable.AppendRow(
                builder,
                MarkdownTable.EscapeCell(module.Module),
                module.Mutants.ToString(CultureInfo.InvariantCulture),
                FormatScore(module.Score));
        }
    }

    private static void AppendNotesSection(StringBuilder builder, IReadOnlyList<string> notes) =>
        MarkdownTable.AppendBulletSection(builder, "### Notes", notes);

    private static void AppendSkippedLargeSection(StringBuilder builder, IReadOnlyList<string> skippedLarge) =>
        MarkdownTable.AppendBulletSection(builder, "### Skipped large test projects", skippedLarge);

    private static string FormatLocation(string file, int line) =>
        MarkdownTable.EscapeCell(file) + ":" + line.ToString(CultureInfo.InvariantCulture);

    // One decimal percent with `%`, or `n/a` when null. Invariant culture.
    private static string FormatScore(double? score)
    {
        if (score is null)
        {
            return "n/a";
        }

        return (score.Value * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    // A code cell: newlines and tabs collapse to one space; `|` escapes
    // to `\|`; control and bidi characters become `?`; an empty cell
    // becomes `(empty)`; a backtick inside switches the cell to a
    // double-backtick span (the form this report uses).
    private static string FormatCodeCell(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "(empty)";
        }

        string collapsed = text
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ');
        collapsed = collapsed.Replace("|", @"\|", StringComparison.Ordinal);
        collapsed = ShownText.Clean(collapsed);
        if (collapsed.Contains('`', StringComparison.Ordinal))
        {
            return "`` " + collapsed + " ``";
        }

        return "`" + collapsed + "`";
    }
}
