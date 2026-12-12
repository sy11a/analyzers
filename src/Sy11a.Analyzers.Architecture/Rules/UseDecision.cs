using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Rules;

public sealed class UseDecision
{
    private UseDecision(
        UseDecisionKind kind,
        string denyId,
        string source,
        string principle,
        ImmutableArray<string> principles,
        ImmutableArray<DebtEdge> debtEdges)
    {
        Kind = kind;
        DenyId = denyId;
        Source = source;
        Principle = principle;
        Principles = principles;
        DebtEdges = debtEdges.IsDefault ? [] : debtEdges;
    }

    public static UseDecision Allowed { get; } = new(
        UseDecisionKind.Allowed,
        string.Empty,
        string.Empty,
        string.Empty,
        [],
        []);

    public UseDecisionKind Kind { get; }

    public string DenyId { get; }

    public string Source { get; }

    public string Principle { get; }

    public ImmutableArray<string> Principles { get; }

    public ImmutableArray<DebtEdge> DebtEdges { get; }

    public bool IsDebtOnly => Kind is UseDecisionKind.Allowed && !DebtEdges.IsEmpty;

    public static UseDecision Denied(string denyId, string source, string principle) =>
        new(UseDecisionKind.Denied, denyId, source, principle, [], []);

    public static UseDecision NotAllowed(ImmutableArray<string> principles)
    {
        return new(
            UseDecisionKind.NotAllowed,
            string.Empty,
            string.Empty,
            string.Empty,
            principles.IsDefault ? [] : principles,
            []);
    }

    public static UseDecision DebtOnlyAllowed(ImmutableArray<DebtEdge> debtEdges) =>
        new(UseDecisionKind.Allowed, string.Empty, string.Empty, string.Empty, [], debtEdges);

    public override string ToString()
    {
        if (Kind is UseDecisionKind.Allowed)
        {
            return DebtEdges.IsEmpty ? "allowed" : "allowed (debt only)";
        }

        return Kind is UseDecisionKind.Denied
            ? "denied by " + DenyId
            : "not allowed";
    }
}
