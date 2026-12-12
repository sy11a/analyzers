namespace Sy11a.Gate.Workspace;

// Classifier both report builders call to split the change's findings
// into failing (block effect, fail-closed) and warnings (warn effect):
// a rule the policy doesn't know is block by default, so an unknown id
// never silently becomes a warning. The kind tag the warnings list
// carries comes from the same policy entry, falling back to "quality"
// when the id is unknown so the tag stays a known label.
public static class ProfileEffects
{
    public static bool IsWarning(string ruleId, RuleKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(ruleId);
        ArgumentNullException.ThrowIfNull(kinds);
        return kinds.TryGet(ruleId, out RuleKindEntry? entry) && entry.Effect is RuleEffect.Warn;
    }

    public static IReadOnlyList<T> TakeWarnings<T>(IList<T> failing, Func<T, string> ruleIdOf, RuleKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(failing);
        ArgumentNullException.ThrowIfNull(ruleIdOf);
        ArgumentNullException.ThrowIfNull(kinds);

        List<T> warnings = [];
        int write = 0;
        for (int read = 0; read < failing.Count; read++)
        {
            T item = failing[read];
            if (IsWarning(ruleIdOf(item), kinds))
            {
                warnings.Add(item);
            }
            else
            {
                failing[write++] = item;
            }
        }

        while (failing.Count > write)
        {
            failing.RemoveAt(failing.Count - 1);
        }

        return warnings;
    }

    public static ProfileFinding MarkWarning(ProfileFinding finding, RuleKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(kinds);

        // The "quality" fallback also answers an id the kinds file does not
        // list (ProfileEffectsTests pins it): in the pipeline MarkWarning only
        // sees findings IsWarning let through, whose ids are known, but the
        // method is public and total.
        string kind = kinds.TryGet(finding.RuleId, out RuleKindEntry? entry) && entry.Kind is RuleKind.Consistency
            ? "consistency"
            : "quality";
        return finding with { Kind = kind, Effect = "warn" };
    }

    // Plan-step4 item 4: an id the kinds file does not list fails closed.
    // The report carries the "unknown" tag so the operator can see the id had
    // no kind; known ids are returned untouched so a finding whose effect the
    // gate already classifies as block stays byte-identical.
    public static ProfileFinding MarkUnknown(ProfileFinding finding, RuleKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(kinds);

        return kinds.TryGet(finding.RuleId, out _)
            ? finding
            : finding with { Kind = "unknown", Effect = "block" };
    }
}
