using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Analyzers.Architecture.Manifest;

// One entry in the manifest's `shape_debt` list (case 0005 step 4
// D1, R-032, S-5): `project` is the assembly name the entry
// silences for, `symbol` is the documentation-comment ID of the
// reported symbol (the type for SYA0201, the member for SYA0202 to
// SYA0204), `rule` is one of SYA0201..SYA0204. `Span` is the entry's
// span in architecture.yaml, used for SYA0205.
public sealed class ShapeDebtEntry
{
    public ShapeDebtEntry(string project, string symbol, string rule, LinePositionSpan span)
    {
        Project = project;
        Symbol = symbol;
        Rule = rule;
        Span = span;
    }

    public string Project { get; }

    public string Symbol { get; }

    public string Rule { get; }

    public LinePositionSpan Span { get; }
}