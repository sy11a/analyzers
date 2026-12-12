using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Gate.Variants;

/// <summary>
/// The per-file habit judge (case 0006 R-044): for every counter that
/// names at least one rule and reaches a leading variant at the base ref,
/// picks the variant the file holds and lists the head sites on changed
/// lines (and the deviations among them). Pure, syntax only, no semantic
/// model.
/// </summary>
public static class FileHabit
{
    /// <summary>
    /// Judges the per-file habit for a file: for every counter in
    /// <paramref name="counters"/> that names at least one rule and whose
    /// base sites have a leading variant, returns that family's head
    /// sites on changed lines (and the deviations among them). The
    /// returned list keeps the input counter order, skipping the rows a
    /// counter cannot contribute.
    /// </summary>
    /// <param name="baseText">The text of the file at the base ref.</param>
    /// <param name="headText">The text of the file at the head ref.</param>
    /// <param name="isChangedLine">
    /// Predicate that returns <see langword="true"/> for every 1-based line the head
    /// considers changed.
    /// </param>
    /// <param name="counters">The counters to judge.</param>
    /// <param name="share">
    /// The minimum share of the base sites one variant must hold to count as the
    /// file's variant, in the half-open interval (0, 1].
    /// </param>
    /// <param name="ct">A token to cancel the walk.</param>
    public static IReadOnlyList<FileHabitFamily> Judge(
        string baseText,
        string headText,
        Func<int, bool> isChangedLine,
        IReadOnlyList<VariantCounter> counters,
        double share,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(baseText);
        ArgumentNullException.ThrowIfNull(headText);
        ArgumentNullException.ThrowIfNull(isChangedLine);
        ArgumentNullException.ThrowIfNull(counters);
        if (share is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(share), share, "Share must be in (0, 1].");
        }

        // Syntax-only parse with the default CSharpParseOptions: `#if` regions
        // guarded by symbols the source does not define are skipped, which matches
        // the counters' census (no semantic model is asked for).
        SyntaxTree baseTree = CSharpSyntaxTree.ParseText(baseText, cancellationToken: ct);
        SyntaxTree headTree = CSharpSyntaxTree.ParseText(headText, cancellationToken: ct);

        List<FileHabitFamily> families = [with(counters.Count)];
        foreach (VariantCounter counter in counters)
        {
            ct.ThrowIfCancellationRequested();

            if (counter.RuleIds.Count is 0)
            {
                continue;
            }

            (string Variant, double Share)? baseVariant = LeadingVariant(counter, baseTree, share, ct);
            if (baseVariant is null)
            {
                continue;
            }

            (IReadOnlyList<HabitSpan> DroppableSites, IReadOnlyList<FileHabitDeviation> Deviations) =
                JudgeCounter(counter, headTree, headText, isChangedLine, baseVariant.Value.Variant, ct);

            families.Add(new FileHabitFamily(
                counter.Family,
                counter.RuleIds,
                counter.RuleIds[0],
                baseVariant.Value.Variant,
                baseVariant.Value.Share,
                DroppableSites,
                Deviations));
        }

        return families;
    }

    // Returns the variant of `counter` at the base ref whose count / total
    // reaches `share`, with the share it held, or null when no variant does.
    // A variant under `share` is not a candidate; among the candidates (at
    // most one can pass when `share` is greater than 0.5) the largest count
    // wins, ties broken on the kebab-case id (ordinal).
    private static (string Variant, double Share)? LeadingVariant(
        VariantCounter counter,
        SyntaxTree baseTree,
        double share,
        CancellationToken ct)
    {
        IReadOnlyDictionary<string, int> counts = counter.Count(baseTree, ct);

        int total = 0;
        foreach (KeyValuePair<string, int> entry in counts)
        {
            total += entry.Value;
        }

        if (total is 0)
        {
            return null;
        }

        List<KeyValuePair<string, int>> candidates = [];
        foreach (KeyValuePair<string, int> entry in counts)
        {
            if ((double)entry.Value / total >= share)
            {
                candidates.Add(entry);
            }
        }

        if (candidates.Count is 0)
        {
            return null;
        }

        candidates.Sort(static (left, right) =>
        {
            int byCount = right.Value.CompareTo(left.Value);
            return byCount is not 0 ? byCount : string.CompareOrdinal(left.Key, right.Key);
        });

        KeyValuePair<string, int> winner = candidates[0];
        return (winner.Key, (double)winner.Value / total);
    }

    // Walks the head sites, picks those on a changed line and the deviations
    // among them. A site is on a changed line when `isChangedLine` is true
    // for any 1-based line the span covers (`GetLineSpan` reports 0-based
    // lines; the +1 brings them to 1-based for the predicate). Every span is
    // emitted as a 1-based line and character HabitSpan (line and character
    // each get +1 from Roslyn's 0-based LinePosition to SARIF's 1-based form).
    // Both lists preserve the source order `Sites` yields them in.
    private static (IReadOnlyList<HabitSpan> DroppableSites, IReadOnlyList<FileHabitDeviation> Deviations) JudgeCounter(
        VariantCounter counter,
        SyntaxTree headTree,
        string headText,
        Func<int, bool> isChangedLine,
        string fileVariant,
        CancellationToken ct)
    {
        List<HabitSpan> droppableSites = [];
        List<FileHabitDeviation> deviations = [];
        foreach (VariantSite site in counter.Sites(headTree, ct))
        {
            FileLinePositionSpan lineSpan = headTree.GetLineSpan(site.Span, ct);
            int startLine = lineSpan.StartLinePosition.Line + 1;
            int endLine = lineSpan.EndLinePosition.Line + 1;

            bool onChangedLine = false;
            for (int line = startLine; line <= endLine; line++)
            {
                if (isChangedLine(line))
                {
                    onChangedLine = true;
                    break;
                }
            }

            if (!onChangedLine)
            {
                continue;
            }

            HabitSpan span = new(
                startLine,
                lineSpan.StartLinePosition.Character + 1,
                endLine,
                lineSpan.EndLinePosition.Character + 1);
            if (IsDroppable(counter, headText, site))
            {
                droppableSites.Add(span);
            }
            if (!string.Equals(site.Variant, fileVariant, StringComparison.Ordinal))
            {
                deviations.Add(new FileHabitDeviation(site.Variant, span));
            }
        }

        return (droppableSites, deviations);
    }

    // track C, 2026-10-19: when in doubt, report.
    // True when a head site's analyzer finding only repeats the family's
    // habit and the lint may drop it. The field-prefix family
    // (FieldPrefixCounter) narrows the drop to identifiers whose "rest"
    // is camelCase: for the underscore variant (the identifier starts with
    // '_') the rest is the part after exactly one leading '_', for the
    // none variant (any other identifier) the rest is the whole identifier;
    // camelCase means non-empty and a first char that `char.IsLower`
    // recognises. Every other family drops every head site on a changed
    // line (the original `ChangedSites` behaviour).
    private static bool IsDroppable(VariantCounter counter, string headText, VariantSite site)
    {
        if (!string.Equals(counter.Family, VariantFamilies.FieldPrefix, StringComparison.Ordinal))
        {
            return true;
        }

        string identifier = headText.Substring(site.Span.Start, site.Span.Length);
        string rest = identifier.Length > 0 && identifier[0] == '_'
            ? identifier[1..]
            : identifier;
        return rest.Length > 0 && char.IsLower(rest[0]);
    }
}
