using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Pack;

// The one-line Markdown for one applicable manifest rule (case 0005
// R-002 item 1): `<from> -> [targets...] [principle] [debt]`. The
// target kinds (`L:`, `M:`, `S:`, `@...`, `@module`, `@other`, plain
// patterns) are the same set the engine's `RuleTargetKind` exposes;
// the diagram's edge view (A -> B, A -.-> B for debt) is rendered by
// `RulesSectionBuilder`'s diagram item, not here.
//
// Used by section 1 ("Rules") and section 2 ("Debt"), so the two
// sections render the same rule the same way.
internal static class RuleItemRenderer
{
    public static string Render(ManifestRule rule)
    {
        List<string> targets = [];
        foreach (RuleTarget target in rule.To)
        {
            targets.Add(RenderTarget(target));
        }

        string debt = rule.Debt ? " debt" : string.Empty;
        return "- " + rule.From + " -> [" + string.Join(", ", targets) + "] [" + rule.Principle + "]" + debt;
    }

    internal static string RenderTarget(RuleTarget target)
    {
        return target.Kind switch
        {
            RuleTargetKind.Layer => "L:" + target.Value,
            RuleTargetKind.Module => "M:" + target.Value,
            RuleTargetKind.Set => "S:" + target.Value,
            RuleTargetKind.PackagedSet => "@" + target.Value,
            RuleTargetKind.NamespacePattern => target.Value,
            RuleTargetKind.ModulePlaceholder => "@module",
            RuleTargetKind.OtherPlaceholder => "@other",
            _ => target.Value,
        };
    }
}