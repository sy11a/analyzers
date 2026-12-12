using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Architecture.Rules;

public sealed class Use
{
    public Use(string sourceNamespace, ISymbol symbol, UsedSymbol used, Location location)
    {
        SourceNamespace = sourceNamespace ?? string.Empty;
        Symbol = symbol;
        Used = used;
        Location = location;
    }

    public string SourceNamespace { get; }

    public ISymbol Symbol { get; }

    public UsedSymbol Used { get; }

    public Location Location { get; }
}
