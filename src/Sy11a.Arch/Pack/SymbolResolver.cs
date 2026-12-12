using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// The shared symbol resolver for `similar`, `refs` and the on-demand queries
// (case 0005 plan Shape 2): one entry point that turns a command-line argument
// into a single `ISymbol`.
//
// Inputs:
//   - a documentation ID (`T:`, `M:`, `P:`, `F:`, `E:`): resolved with
//     `DocumentationCommentId.GetSymbolsForDeclarationId` against every loaded
//     compilation, deduplicated by doc id (the same id in several projects,
//     linked files or the same compilation is ONE symbol, per R-005);
//   - a fully qualified name without parameters: walked as a path of
//     namespace and type segments (the FQN form for a nested type is
//     `Outer.Inner`); generics are looked up by their name without
//     arity, so several arities make it ambiguous; or, with a final
//     member-name segment, walked as a containing type plus a member
//     lookup on the type.
//
// Only symbols declared in the loaded solution's source count (a metadata-only
// match is dropped).
//
// Errors:
//   - no match anywhere is `unknown symbol <arg>` (exit 1);
//   - several distinct doc ids is `ambiguous symbol <arg>` (exit 1), listing
//     the candidates' documentation ids sorted ordinally.
internal static class SymbolResolver
{
    public static SymbolOutcome Resolve(
        string argument,
        LoadedSolution loaded,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(argument);
        ArgumentNullException.ThrowIfNull(loaded);

        IReadOnlyList<ISymbol> resolved = ResolveInternal(argument, loaded, cancellationToken);
        return Distill(resolved, argument);
    }

    private static IReadOnlyList<ISymbol> ResolveInternal(string argument, LoadedSolution loaded, CancellationToken cancellationToken)
    {
        return IsDocumentationId(argument)
            ? ResolveByDocId(argument, loaded, cancellationToken)
            : ResolveByQualifiedName(argument, loaded, cancellationToken);
    }

    private static bool IsDocumentationId(string argument)
        => argument.Length >= 2 && argument[1] is ':' && IsDocIdPrefix(argument[0]);

    private static bool IsDocIdPrefix(char c)
        => c is 'T' or 'M' or 'P' or 'F' or 'E';

    private static IReadOnlyList<ISymbol> ResolveByDocId(string id, LoadedSolution loaded, CancellationToken cancellationToken)
    {
        // The same documentation id found in several projects (linked files,
        // several target frameworks) is ONE symbol. We dedupe by doc id, not
        // by `SymbolEqualityComparer.Default`: Roslyn 5.0's
        // `GetSymbolsForDeclarationId` can list the same type twice for a
        // single compilation, and the equality comparer does not collapse
        // linked-file duplicates across assemblies.
        HashSet<string> seenIds = [with(StringComparer.Ordinal)];
        List<ISymbol> unique = [];
        foreach (LoadedProject project in loaded.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (ISymbol symbol in DocumentationCommentId.GetSymbolsForDeclarationId(id, project.Compilation))
            {
                if (!IsDeclaredInSource(symbol))
                {
                    continue;
                }

                string? sid = symbol.GetDocumentationCommentId();
                if (!string.IsNullOrEmpty(sid) && seenIds.Add(sid))
                {
                    unique.Add(symbol);
                }
            }
        }

        return unique;
    }

    private static IReadOnlyList<ISymbol> ResolveByQualifiedName(string qualifiedName, LoadedSolution loaded, CancellationToken cancellationToken)
    {
        string[] segments = qualifiedName.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length is 0)
        {
            return [];
        }

        HashSet<string> seenIds = [with(StringComparer.Ordinal)];
        List<ISymbol> unique = [];

        // Type path: every segment is a namespace or a (possibly nested) type.
        // We walk the namespace and type tree by simple name (no arity for
        // generics, so `List` matches both `List<T>` and `List<T1,T2>` when
        // both exist in the same slot); the doc-id dedup turns several arities
        // into an ambiguous outcome.
        CollectTypePath(loaded, segments, seenIds, unique, cancellationToken);

        // Member fallback: the FQN doesn't match a type path but the prefix
        // resolves to a type whose member has the last segment's name. The
        // type-first path already covered the bare `Outer.Inner` case (a
        // nested type); this fallback is for `Acme.Order.Place` when `Place`
        // is a member, not a type.
        if (unique.Count is 0 && segments.Length > 1)
        {
            CollectMembersOfPrefix(loaded, segments[..^1], segments[^1], seenIds, unique, cancellationToken);
        }

        return unique;
    }

    // Walk each loaded project's global namespace looking for a path of
    // namespace-or-type segments by simple name. Every match is collected
    // (a missing slot skips that branch, several arities of a generic
    // produce several matches), then the outer doc-id dedup collapses
    // duplicates across projects.
    private static void CollectTypePath(
        LoadedSolution loaded,
        string[] segments,
        HashSet<string> seenIds,
        List<ISymbol> unique,
        CancellationToken cancellationToken)
    {
        foreach (LoadedProject project in loaded.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WalkIntoScope(project.Compilation.GlobalNamespace, segments, 0, seenIds, unique, cancellationToken);
        }
    }

    private static void WalkIntoScope(
        INamespaceOrTypeSymbol scope,
        string[] segments,
        int index,
        HashSet<string> seenIds,
        List<ISymbol> unique,
        CancellationToken cancellationToken)
    {
        string name = segments[index];
        foreach (ISymbol member in scope.GetMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(member.Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            if (index == segments.Length - 1)
            {
                if (member is INamedTypeSymbol type && IsDeclaredInSource(type))
                {
                    AddUnique(type, seenIds, unique);
                }

                continue;
            }

            if (member is INamespaceOrTypeSymbol nested && IsDeclaredInSource(nested))
            {
                WalkIntoScope(nested, segments, index + 1, seenIds, unique, cancellationToken);
            }
        }
    }

    // Member lookup on every type the prefix path matches. The prefix
    // walk keeps the same dedup-by-doc-id rule, and the member matches
    // are added through it too, so the resolver's overall outcome is
    // still a single symbol, unknown, or ambiguous.
    private static void CollectMembersOfPrefix(
        LoadedSolution loaded,
        string[] prefix,
        string memberName,
        HashSet<string> seenIds,
        List<ISymbol> unique,
        CancellationToken cancellationToken)
    {
        foreach (LoadedProject project in loaded.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<ISymbol> prefixMatches = [];
            HashSet<string> prefixSeen = [with(StringComparer.Ordinal)];
            WalkIntoScope(project.Compilation.GlobalNamespace, prefix, 0, prefixSeen, prefixMatches, cancellationToken);
            foreach (ISymbol container in prefixMatches)
            {
                if (container is not INamedTypeSymbol containing)
                {
                    continue;
                }

                foreach (ISymbol member in containing.GetMembers())
                {
                    if (!string.Equals(member.Name, memberName, StringComparison.Ordinal) || !IsDeclaredInSource(member))
                    {
                        continue;
                    }

                    AddUnique(member, seenIds, unique);
                }
            }
        }
    }

    private static void AddUnique(ISymbol symbol, HashSet<string> seenIds, List<ISymbol> unique)
    {
        string? id = symbol.GetDocumentationCommentId();
        if (string.IsNullOrEmpty(id) || !seenIds.Add(id))
        {
            return;
        }

        unique.Add(symbol);
    }

    private static bool IsDeclaredInSource(ISymbol symbol)
    {
        foreach (Location location in symbol.Locations)
        {
            if (location.IsInSource)
            {
                return true;
            }
        }

        return false;
    }

    private static SymbolOutcome Distill(IReadOnlyList<ISymbol> symbols, string argument)
    {
        if (symbols.Count is 0)
        {
            return new SymbolOutcome.Unknown(argument);
        }

        if (symbols.Count is 1)
        {
            return new SymbolOutcome.Resolved(symbols[0]);
        }

        List<string> docIds = [];
        foreach (ISymbol symbol in symbols)
        {
            string? id = symbol.GetDocumentationCommentId();
            if (!string.IsNullOrEmpty(id))
            {
                docIds.Add(id);
            }
        }

        docIds.Sort(StringComparer.Ordinal);
        return new SymbolOutcome.Ambiguous(argument, docIds);
    }
}