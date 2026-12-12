using Microsoft.CodeAnalysis;

namespace Sy11a.Test;

// The banned-symbol lists of one tier (or a cumulative pair) in the form
// BannedApiAnalyzers reads them (R-022, R-023, R-085): one ID per line, an
// optional message after the first `;`, blank lines and `//` comments
// skipped. The IDs are declaration IDs (`T:`, `N:`, `P:`, `M:`) the analyzer
// matches against `DocumentationCommentId.CreateDeclarationId`, which folds
// merged namespaces back to their canonical assembly identity and never
// compares a namespace symbol to a partial one.
//
// The tool ships the small tier's small list on its own (T26b-1, R-022
// cumulative), and a medium project's compilation is the input: the
// embedded list is the only authoritative source, so this class is the
// single place that turns the file text into a set.
internal sealed class SmallTierBannedList
{
    private readonly HashSet<string> _declarationIds = [with(StringComparer.Ordinal)];

    private SmallTierBannedList()
    {
    }

    public static SmallTierBannedList Parse(IEnumerable<string> fileTexts)
    {
        ArgumentNullException.ThrowIfNull(fileTexts);

        SmallTierBannedList list = new();
        foreach (string text in fileTexts)
        {
            Accumulate(text, list._declarationIds);
        }

        return list;
    }

    private static void Accumulate(string text, HashSet<string> ids)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r').Trim();
            if (line.Length is 0 || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            int semi = line.IndexOf(';', StringComparison.Ordinal);
            string id = (semi < 0 ? line : line[..semi]).Trim();
            if (id.Length > 0)
            {
                _ = ids.Add(id);
            }
        }
    }

    // The match BannedApiAnalyzers performs: take the symbol's declaration
    // ID and check it, then walk the containing type chain and the
    // containing-namespace chain up to (not including) the global
    // namespace. A null or empty declaration ID (locals, parameters,
    // labels) never matches.
    //
    // The same logic lets the small list's `T:HttpClient`, `P:DateTime.Now`
    // and `M:Thread.Sleep` entries match the call site without having to
    // specify a precise overload: BannedApiAnalyzers treats a `T:` entry as
    // banning every member of that type. We do the same: a `T:` ID matches
    // when the symbol is a member of the type, when the type itself is
    // being banned, and when the namespace ancestor is banned.
    public bool IsBanned(ISymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);

        ISymbol start = (symbol as IMethodSymbol)?.ReducedFrom ?? symbol;
        ISymbol probe = start.OriginalDefinition;
        for (ISymbol? current = probe; current is not null; current = current.ContainingType)
        {
            if (MatchesId(current))
            {
                return true;
            }
        }

        for (INamespaceSymbol? ns = probe.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            if (MatchesId(ns))
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchesId(ISymbol symbol)
    {
        string? id = DocumentationCommentId.CreateDeclarationId(symbol);
        return id is { Length: > 0 } && _declarationIds.Contains(id);
    }
}
