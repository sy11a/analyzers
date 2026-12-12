using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Pack;

// The three outcomes of the resolver: `Resolved` (exit 0), `Unknown`
// (no match, exit 1) and `Ambiguous` (several distinct doc ids, exit
// 1). The empty-argument case is the command's own hint (exit 2); it
// never reaches the resolver, so it has no outcome here. The three
// cases are records so the callers can switch on type and pull the
// data they need.
internal abstract record SymbolOutcome
{
    internal sealed record Resolved(ISymbol Symbol) : SymbolOutcome;

    internal sealed record Unknown(string Argument) : SymbolOutcome;

    internal sealed record Ambiguous(string Argument, IReadOnlyList<string> CandidateIds) : SymbolOutcome;

    private SymbolOutcome() { }
}