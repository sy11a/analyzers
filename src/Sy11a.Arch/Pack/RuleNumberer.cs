using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Pack;

// One unique base name per rule, derived from the manifest and the order
// rules are collected in (case 0005 R-002 item 1, R-009):
//   - sort the rules by `From` (ordinal) then by the rendered targets
//     (`RuleItemRenderer.RenderTarget`) then by `Principle` (ordinal);
//     two rules with the same `From` always sit together so the per-`From`
//     counter cannot reset between them (a reset is how
//     `DebtSectionBuilder.CollectRuleDebt` ended up with two
//     `rule/Billing/layering#1` items when one was found through
//     namespace `Billing.X` and the other through `Billing.Y`); the
//     `Principle` tie-breaker pins equal-`From`/equal-targets pairs in a
//     fixed order regardless of the input order;
//   - then number each `From` group: `From/Principle#1`,
//     `From/Principle#2`, ...; even two rules sharing both `From` and
//     `Principle` get distinct names, so the Cut list's count and its
//     names always agree without a dedup.
//
// Numbering is per section: the same `ManifestRule` is numbered afresh in
// section 1 ("Rules") and in section 2 ("Debt"), so the two sections each
// get a self-contained Cut list. The returned `Name` is the base name
// ("From/Principle#n"); section 1 uses it directly, section 2 prefixes
// `rule/`.
internal static class RuleNumberer
{
    public static List<NamedRule> SortAndNumber(IEnumerable<ManifestRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        List<ManifestRule> ordered = [.. rules];
        ordered.Sort(static (a, b) =>
        {
            int fromCmp = string.CompareOrdinal(a.From, b.From);
            if (fromCmp is not 0)
            {
                return fromCmp;
            }

            int targetCmp = CompareRenderedTargets(a, b);
            return targetCmp is not 0 ? targetCmp : string.CompareOrdinal(a.Principle, b.Principle);
        });

        List<NamedRule> result = [with(ordered.Count)];
        string? prevFrom = null;
        int ordinal = 0;
        foreach (ManifestRule rule in ordered)
        {
            if (prevFrom is null || !string.Equals(prevFrom, rule.From, StringComparison.Ordinal))
            {
                ordinal = 1;
                prevFrom = rule.From;
            }
            else
            {
                ordinal++;
            }

            string name = rule.From + "/" + rule.Principle + "#" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
            result.Add(new NamedRule(rule, name));
        }

        return result;
    }

    private static int CompareRenderedTargets(ManifestRule a, ManifestRule b)
    {
        int lenCmp = a.To.Length.CompareTo(b.To.Length);
        if (lenCmp is not 0)
        {
            return lenCmp;
        }

        for (int i = 0; i < a.To.Length; i++)
        {
            int cmp = string.CompareOrdinal(RuleItemRenderer.RenderTarget(a.To[i]), RuleItemRenderer.RenderTarget(b.To[i]));
            if (cmp is not 0)
            {
                return cmp;
            }
        }

        return 0;
    }

    internal sealed record NamedRule(ManifestRule Rule, string Name);
}
