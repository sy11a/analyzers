using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Pack;

// Section 3 ("References") of the `refs` query (case 0005 R-005). One item
// per `SymbolFinder.FindReferencesAsync` location over the loaded solution:
//
//   - item line: `- <repo-relative path>:<line> <containing member doc id or type>`,
//     the line of the *reference* (the syntax span's start, 1-based). The
//     containing member is the nearest enclosing member declaration; when no
//     member is found, the containing type's doc id is used;
//   - item name: `ref/<path>:<line>:<column>`, the column is 1-based;
//   - sorted by path, then line, then column;
//   - deduplicated (the same source span may be reported by several projects
//     through a linked file);
//   - declarations are not references; candidate locations are skipped
//     (Roslyn's `IsCandidateLocation` filter on `ReferenceLocation`);
//   - implicit references are skipped: `ReferenceLocation.IsImplicit` is
//     set when Roslyn synthesises the use (a base constructor call, an
//     `await foreach` on a pattern-disposable value, ...). The user
//     wrote nothing there, so the reference is out;
//   - zero matches: a single `- no references` item, the heading stays.
internal static class ReferencesSectionBuilder
{
    public static async Task<PackSection> BuildAsync(
        ISymbol symbol,
        LoadedSolution loaded,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        Dictionary<TextSpanKey, ReferenceEntry> entries = await CollectEntriesAsync(
            symbol, loaded, repositoryRoot, cancellationToken).ConfigureAwait(false);

        if (entries.Count is 0)
        {
            PackItem noReferences = new(
                Name: "no-references",
                Text: "- no references");
            return new PackSection("References", [noReferences]);
        }

        List<PackItem> items = RenderItems(entries);
        return new PackSection("References", items);
    }

    private static async Task<Dictionary<TextSpanKey, ReferenceEntry>> CollectEntriesAsync(
        ISymbol symbol,
        LoadedSolution loaded,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        Dictionary<TextSpanKey, ReferenceEntry> entries = [];
        IEnumerable<ReferencedSymbol> references = await SymbolFinder.FindReferencesAsync(symbol, loaded.Solution, cancellationToken).ConfigureAwait(false);
        foreach (ReferencedSymbol referenced in references)
        {
            foreach (ReferenceLocation location in referenced.Locations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (location.IsCandidateLocation || location.IsImplicit)
                {
                    continue;
                }

                await TryAddAsync(location, entries, repositoryRoot, cancellationToken).ConfigureAwait(false);
            }
        }

        return entries;
    }

    private static async Task TryAddAsync(
        ReferenceLocation location,
        Dictionary<TextSpanKey, ReferenceEntry> entries,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        ReferenceRow? row = ResolveRow(location, repositoryRoot, cancellationToken);
        if (row is null)
        {
            return;
        }

        TextSpanKey key = new(row.RepoRelative, row.Line, row.Column);
        if (entries.ContainsKey(key))
        {
            return;
        }

        string containingId = await ResolveContainingIdAsync(location, cancellationToken).ConfigureAwait(false);
        entries.Add(key, new ReferenceEntry(key, BuildItem(row, containingId)));
    }

    private static List<PackItem> RenderItems(Dictionary<TextSpanKey, ReferenceEntry> entries)
    {
        List<ReferenceEntry> ordered = [.. entries.Values];
        ordered.Sort(static (a, b) =>
        {
            int pathCmp = string.CompareOrdinal(a.Key.Path, b.Key.Path);
            if (pathCmp is not 0)
            {
                return pathCmp;
            }

            int lineCmp = a.Key.Line.CompareTo(b.Key.Line);
            return lineCmp is not 0 ? lineCmp : a.Key.Column.CompareTo(b.Key.Column);
        });

        List<PackItem> items = [];
        foreach (ReferenceEntry entry in ordered)
        {
            items.Add(new PackItem(BuildName(entry.Key), entry.Text));
        }

        return items;
    }

    private static ReferenceRow? ResolveRow(
        ReferenceLocation location,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        SyntaxTree? tree = location.Location.SourceTree;
        if (tree is null || location.Document.FilePath is not { } path)
        {
            return null;
        }

        FileLinePositionSpan lineSpan = tree.GetLineSpan(location.Location.SourceSpan, cancellationToken);
        string repoRelative = PathHelper.MakeRepoRelative(path, repositoryRoot);
        return new ReferenceRow(
            RepoRelative: repoRelative,
            Line: lineSpan.StartLinePosition.Line + 1,
            Column: lineSpan.StartLinePosition.Character + 1);
    }

    // Walk the ancestors looking for the declaration whose doc id the
    // reference should be filed under. The traversal order matters:
    //   - `BaseTypeDeclarationSyntax` is checked first because it is
    //     itself a `MemberDeclarationSyntax` and would otherwise match
    //     the generic member branch with a type's symbol, leaving
    //     `FindEnclosingTypeIdAsync` unreachable (dead code in the
    //     prior version);
    //   - fields and event fields have no symbol of their own; the
    //     symbols live on the variable declarators, and we return the
    //     declarator whose span contains the reference;
    //   - the walk stops before any namespace declaration: a reference
    //     to a base list or an attribute on a top-level type would
    //     otherwise surface an `N:` id;
    //   - members (methods, properties, events) yield their declared
    //     symbol's doc id.
    private static async Task<string> ResolveContainingIdAsync(
        ReferenceLocation location,
        CancellationToken cancellationToken)
    {
        SyntaxTree? tree = location.Location.SourceTree;
        if (tree is null)
        {
            return "-";
        }

        SyntaxNode root = await tree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        SyntaxNode? node = root.FindNode(location.Location.SourceSpan);

        for (SyntaxNode? current = node; current is not null; current = current.Parent)
        {
            if (current is BaseNamespaceDeclarationSyntax or FileScopedNamespaceDeclarationSyntax)
            {
                return "-";
            }

            string? id = current switch
            {
                BaseTypeDeclarationSyntax typeDecl => await DeclaredIdAsync(location.Document, typeDecl, cancellationToken).ConfigureAwait(false),
                BaseFieldDeclarationSyntax field => await FieldDeclaratorIdAsync(location.Document, field, location.Location.SourceSpan, cancellationToken).ConfigureAwait(false),
                MemberDeclarationSyntax member => await DeclaredIdAsync(location.Document, member, cancellationToken).ConfigureAwait(false),
                _ => null,
            };

            if (!string.IsNullOrEmpty(id))
            {
                return id;
            }
        }

        return "-";
    }

    private static async Task<string?> DeclaredIdAsync(
        Document document,
        SyntaxNode node,
        CancellationToken cancellationToken)
    {
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        ISymbol? symbol = model?.GetDeclaredSymbol(node, cancellationToken);
        if (symbol is null)
        {
            return null;
        }

        return symbol.GetDocumentationCommentId();
    }

    private static async Task<string?> FieldDeclaratorIdAsync(
        Document document,
        BaseFieldDeclarationSyntax field,
        TextSpan referenceSpan,
        CancellationToken cancellationToken)
    {
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return null;
        }

        // In a field with several declarators, the reference is filed
        // under the declarator whose span contains it; fall back to the
        // first declarator when none contains the span (the reference
        // sits on the field's type or on one of its attributes, ...).
        foreach (VariableDeclaratorSyntax declarator in field.Declaration.Variables)
        {
            if (!declarator.Span.Contains(referenceSpan))
            {
                continue;
            }

            ISymbol? symbol = model.GetDeclaredSymbol(declarator, cancellationToken);
            if (symbol is null)
            {
                continue;
            }

            string? id = symbol.GetDocumentationCommentId();
            if (!string.IsNullOrEmpty(id))
            {
                return id;
            }
        }

        foreach (VariableDeclaratorSyntax declarator in field.Declaration.Variables)
        {
            ISymbol? symbol = model.GetDeclaredSymbol(declarator, cancellationToken);
            if (symbol is null)
            {
                continue;
            }

            string? id = symbol.GetDocumentationCommentId();
            if (!string.IsNullOrEmpty(id))
            {
                return id;
            }
        }

        return null;
    }

    private static string BuildItem(ReferenceRow row, string containingId)
    {
        return "- " + row.RepoRelative + ":" + row.Line.ToString(CultureInfo.InvariantCulture)
            + " " + containingId;
    }

    private static string BuildName(TextSpanKey key)
    {
        return "ref/" + key.Path + ":" + key.Line.ToString(CultureInfo.InvariantCulture)
            + ":" + key.Column.ToString(CultureInfo.InvariantCulture);
    }

    private sealed record TextSpanKey(string Path, int Line, int Column);

    private sealed record ReferenceRow(string RepoRelative, int Line, int Column);

    private sealed record ReferenceEntry(TextSpanKey Key, string Text);
}