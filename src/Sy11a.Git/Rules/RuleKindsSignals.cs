using Sy11a.Gate;

namespace Sy11a.Git.Rules;

// The comparison of the rule-kind policy at the base and at the head of a
// change (case 0010 R-052, spec C-6): a rule whose effect changes from
// `warn` to `block` makes the gate stricter.
//
// The comparison is pure: it reads the effects of the two revisions and
// answers which rules block at the head but only warned at the base. The
// effects of a revision come from `EffectsOf`, which parses the text of
// the rule-kinds file of that revision. Parse errors are left to the
// caller, which turns them into a ToolProblem (R-011).
internal static class RuleKindsSignals
{
    public static IReadOnlyList<string> Compare(
        IReadOnlyDictionary<string, RuleEffect> baseEffects,
        IReadOnlyDictionary<string, RuleEffect> headEffects)
    {
        // The ids of both revisions, in ordinal order.
        SortedSet<string> ids = [with(StringComparer.Ordinal)];
        ids.UnionWith(baseEffects.Keys);
        ids.UnionWith(headEffects.Keys);

        List<string> signals = [];
        foreach (string id in ids)
        {
            if (!baseEffects.TryGetValue(id, out RuleEffect baseEffect)
                || baseEffect is not RuleEffect.Warn)
            {
                // A new entry is no signal, including a new blocking entry:
                // an id with no entry already blocks, so the explicit entry
                // does not make the gate stricter (R-052, spec C-6). A base
                // entry that blocks and is removed or becomes a warning is
                // no signal either: the head does not make that rule stricter.
                continue;
            }

            if (headEffects.TryGetValue(id, out RuleEffect headEffect))
            {
                if (headEffect is RuleEffect.Block)
                {
                    signals.Add($"blocks {id}");
                }

                continue;
            }

            // Removing a warning entry makes the rule unknown, and an
            // unknown rule blocks (R-052, spec C-6).
            signals.Add($"blocks {id} (no entry: an unknown rule blocks)");
        }

        return signals;
    }

    // The effect of every rule of a text, by id. A text that is not there
    // holds no entries, and the entries of a text that is there are read
    // once: the last entry of an id wins, as the policy file holds no
    // duplicate id.
    //
    // Only the effect matters: a change of kind or variant does not make
    // the gate stricter (R-052, spec C-6).
    //
    // The caller reads the effects of each revision on its own, so that a
    // text the gate cannot read is a problem of that revision alone
    // (R-011).
    internal static IReadOnlyDictionary<string, RuleEffect> EffectsOf(string? text)
    {
        Dictionary<string, RuleEffect> effects = [with(StringComparer.Ordinal)];
        if (text is null)
        {
            return effects;
        }

        foreach (RuleKindEntry entry in RuleKinds.Parse(text).Entries)
        {
            effects[entry.Id] = entry.Effect;
        }

        return effects;
    }
}
