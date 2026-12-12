using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.Architecture.Manifest;

// One rule target as parsed from architecture.yaml. Used both by the
// analyzer (to render SYA0004 with the manifest's own spelling) and by the
// arch tool's profile mode (to build an edge key that reads the same at the
// base ref and at the head, plan step 5 point 3 / S-5). Value is the raw
// text after the kind prefix was stripped on read ('Shared', 'Acme.Web',
// 'N:Acme.*'); TargetAsWritten() restores the prefix for places that need
// the form the manifest itself used.
public sealed class RuleTarget
{
    public RuleTarget(RuleTargetKind kind, string value, LinePositionSpan span, NamespacePattern? pattern = null)
    {
        Kind = kind;
        Value = value;
        Span = span;
        Pattern = pattern;
    }

    public RuleTargetKind Kind { get; }

    public string Value { get; }

    public LinePositionSpan Span { get; }

    public NamespacePattern? Pattern { get; }

    // The target text as it appears in architecture.yaml. NamespacePattern
    // and PackagedSet have a prefix that TargetAsWritten prepends; every
    // other kind writes Value back unchanged. One definition lives here so
    // the analyzer's SYA0004 and the arch tool's profile-mode debt-edge key
    // (R-052) render and key identically.
    public string TargetAsWritten()
    {
        return Kind switch
        {
            RuleTargetKind.NamespacePattern => "N:" + Value,
            RuleTargetKind.PackagedSet => "@" + Value,
            _ => Value,
        };
    }
}
