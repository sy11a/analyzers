using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Rules;

// The SYA0001 ("a use no rule allows"), SYA0002 ("a denied API") and
// SYA0005 ("a new use of a debt edge in a file that did not use it") message
// text, defined once. DependencyAnalyzer reports it through a `"{0}"`
// message format that appends the rule's fix sentence, and
// `sy11a-arch check --changed --workspace` (case 0006) prints the same
// text for the uses it walks itself, so the two sides name the same
// problem; the analyzer adds the fix on top of it.
public static class UseMessages
{
    public static string NotAllowed(Use use, UseDecision decision)
    {
        return "'" + use.SourceNamespace + "' uses '" + use.Symbol.ToDisplayString()
            + "' (" + use.Used.TargetNamespace + "), which no rule in architecture.yaml allows"
            + NotAllowedSuffix(use.SourceNamespace, decision.Principles);
    }

    public static string Denied(Use use, UseDecision decision)
    {
        return "[" + decision.Principle + "] '" + use.Symbol.ToDisplayString()
            + "' is denied for '" + use.SourceNamespace + "' by " + decision.Source;
    }

    // SYA0005 (R-052, S-5): the use is allowed only because debt edges
    // list it, and the file used none of them at the base ref. The edge
    // argument is the use's FIRST debt edge (the order RuleEngine built
    // DebtEdges in, i.e. manifest order); one finding per use.
    public static string DebtEdgeNotUsedAtBase(Use use, DebtEdge edge, string baseRef)
    {
        return "'" + use.SourceNamespace + "' uses '" + use.Symbol.ToDisplayString()
            + "' (" + use.Used.TargetNamespace + ") through the debt edge '"
            + edge.Rule.From + "' → '" + edge.Target.TargetAsWritten()
            + "', which this file did not use at " + baseRef;
    }

    private static string NotAllowedSuffix(string sourceNamespace, ImmutableArray<string> principles)
    {
        return principles.Length is 0
            ? " (no rule applies to '" + sourceNamespace + "')"
            : " (rules for '" + sourceNamespace + "': " + string.Join(", ", principles) + ")";
    }
}
