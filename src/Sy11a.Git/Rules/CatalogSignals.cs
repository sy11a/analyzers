namespace Sy11a.Git.Rules;

// The signals of the catalog of the rules (case 0010 R-052, spec C-6):
// the rules the head adds, and the default severities and decisions it
// raises for the rules the base holds.
//
// The comparison is pure: it reads the rules of the catalog at the base
// and at the head and answers which of them make the gate stricter. The
// rule reads the two revisions and hands them over.
internal static class CatalogSignals
{
    // The signals of two versions of a catalog: the rules the head adds
    // (the ids the base does not hold), and the default severities and
    // decisions it raises for rules the base holds (R-052, spec C-6).
    internal static IReadOnlyList<string> CatalogRuleSignals(
        IReadOnlyList<GateSignals.CatalogRule> baseRules,
        IReadOnlyList<GateSignals.CatalogRule> headRules)
    {
        Dictionary<string, GateSignals.CatalogRule> baseById = [with(StringComparer.Ordinal)];
        foreach (GateSignals.CatalogRule rule in baseRules)
        {
            baseById[rule.Id] = rule;
        }

        List<string> signals = [];
        foreach (string id in GateSignals.Missing(headRules.Select(static rule => rule.Id), baseById.Keys))
        {
            signals.Add($"adds {id}");
        }

        foreach (GateSignals.CatalogRule headRule in headRules)
        {
            if (!baseById.TryGetValue(headRule.Id, out GateSignals.CatalogRule baseRule))
            {
                continue;
            }

            string? defaultRaise = CatalogRaiseSignal(
                headRule.Id,
                "default severity",
                baseRule.DefaultSeverity,
                headRule.DefaultSeverity);
            if (defaultRaise is not null)
            {
                signals.Add(defaultRaise);
            }

            string? decisionRaise = CatalogRaiseSignal(
                headRule.Id,
                "decision",
                baseRule.Decision,
                headRule.Decision);
            if (decisionRaise is not null)
            {
                signals.Add(decisionRaise);
            }
        }

        return signals;
    }

    // A raised severity of the catalog: the rank of the head severity and
    // the rank of the base severity say whether the head raises it, and
    // the message names the kind of the severity and the rule (R-052,
    // spec C-6). A severity the head gives no rank is no signal.
    private static string? CatalogRaiseSignal(
        string id,
        string kind,
        string? baseSeverity,
        string? headSeverity)
    {
        if (GateSignals.CatalogRank(headSeverity) is not int headRank)
        {
            return null;
        }

        int? baseRank = GateSignals.CatalogRank(baseSeverity);
        if (!GateSignals.IsRaise(baseRank, headRank))
        {
            return null;
        }

        if (baseRank is null)
        {
            return $"raises the {kind} of {id} to {headSeverity}";
        }

        return $"raises the {kind} of {id} from {baseSeverity} to {headSeverity}";
    }
}
