using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ManifestRule
{
    public ManifestRule(string from, ImmutableArray<RuleTarget> to, string principle, bool debt, string? reason, LinePositionSpan span)
    {
        From = from;
        To = to.IsDefault ? [] : to;
        Principle = principle;
        Debt = debt;
        Reason = reason;
        Span = span;
    }

    public string From { get; }

    public ImmutableArray<RuleTarget> To { get; }

    public string Principle { get; }

    public bool Debt { get; }

    public string? Reason { get; }

    public LinePositionSpan Span { get; }
}
