using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Analyzers.Architecture.Rules;

public static class UseWalker
{
    // Contexts where the name is a declaration or an import, not a use: a
    // using or extern alias directive, a namespace declaration, or the
    // compilation unit.
    private static readonly ImmutableHashSet<SyntaxKind> _excludingContextKinds =
    [
        SyntaxKind.UsingDirective,
        SyntaxKind.ExternAliasDirective,
        SyntaxKind.NamespaceDeclaration,
        SyntaxKind.FileScopedNamespaceDeclaration,
        SyntaxKind.CompilationUnit,
    ];

    // Syntax kinds that are still names or type references: the walk must keep
    // climbing because a name inside a name is still a candidate use.
    private static readonly ImmutableHashSet<SyntaxKind> _transparentContextKinds =
    [
        SyntaxKind.IdentifierName,
        SyntaxKind.QualifiedName,
        SyntaxKind.AliasQualifiedName,
        SyntaxKind.GenericName,
        SyntaxKind.PredefinedType,
        SyntaxKind.NullableType,
        SyntaxKind.ArrayType,
        SyntaxKind.PointerType,
        SyntaxKind.TupleType,
        SyntaxKind.OmittedTypeArgument,
        SyntaxKind.FunctionPointerType,
        SyntaxKind.RefType,
        SyntaxKind.ScopedType,
        SyntaxKind.NameEquals,
    ];

    public static bool TryGetUse(SyntaxNode node, SemanticModel model, CancellationToken ct, out Use? use)
    {
        use = null;
        if (node is PredefinedTypeSyntax predefined && predefined.Keyword.IsKind(SyntaxKind.VoidKeyword))
        {
            return false;
        }

        if (node is IdentifierNameSyntax { IsVar: true }
            || IsInnerPartOfQualifiedName(node)
            || IsExcludedContext(node))
        {
            return false;
        }

        SymbolInfo symbolInfo = model.GetSymbolInfo(node, ct);
        ISymbol? symbol = symbolInfo.Symbol ?? (symbolInfo.CandidateSymbols.Length is 1 ? symbolInfo.CandidateSymbols[0] : null);
        if (symbol is not INamedTypeSymbol and not IMethodSymbol and not IPropertySymbol and not IFieldSymbol and not IEventSymbol
            || symbol.Kind is SymbolKind.ErrorType or SymbolKind.DynamicType
            || IsAnonymousOrContainedByAnonymous(symbol))
        {
            return false;
        }

        string sourceNamespace = NamespaceOf(model.GetEnclosingSymbol(node.SpanStart, ct));
        UsedSymbol used = UsedSymbol.From(symbol);
        use = new Use(sourceNamespace, symbol, used, node.GetLocation());
        return true;
    }

    // descendIntoTrivia must be true: DependencyAnalyzer's syntax-node actions
    // also fire inside documentation-comment trivia, so a name in a cref is a use.
    // Names in paramref/typeparamref bind to parameters, which TryGetUse drops.
    // Walk and the analyzer must agree node for node.
    public static ImmutableArray<Use> Walk(SyntaxTree tree, SemanticModel model, CancellationToken ct)
    {
        ImmutableArray<Use>.Builder builder = ImmutableArray.CreateBuilder<Use>();
        foreach (SyntaxNode node in tree.GetRoot(ct).DescendantNodes(descendIntoTrivia: true))
        {
            if (node is not (IdentifierNameSyntax or GenericNameSyntax or PredefinedTypeSyntax))
            {
                continue;
            }

            if (TryGetUse(node, model, ct, out Use? use))
            {
                builder.Add(use!);
            }
        }

        return builder.ToImmutable();
    }

    // The one namespace-of-symbol selection, shared with
    // DependencyAnalyzer (which feeds it the symbols of the
    // source-namespace registration): the analyzer and the walk must
    // agree symbol for symbol, so the mapping lives once, here.
    internal static string NamespaceOf(ISymbol? symbol)
    {
        if (symbol is INamespaceSymbol namespaceSymbol)
        {
            return namespaceSymbol.IsGlobalNamespace ? string.Empty : namespaceSymbol.ToDisplayString();
        }

        return symbol?.ContainingNamespace is { IsGlobalNamespace: false } containing
            ? containing.ToDisplayString()
            : string.Empty;
    }

    private static bool IsAnonymousOrContainedByAnonymous(ISymbol symbol)
    {
        for (INamedTypeSymbol? type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
             type is not null;
             type = type.ContainingType)
        {
            if (type.IsAnonymousType)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInnerPartOfQualifiedName(SyntaxNode node)
    {
        for (SyntaxNode? current = node; current is not null; current = current.Parent)
        {
            if (current.Parent is not QualifiedNameSyntax and not AliasQualifiedNameSyntax)
            {
                return false;
            }

            if ((current.Parent is QualifiedNameSyntax qualified && ReferenceEquals(qualified.Left, current))
                || (current.Parent is AliasQualifiedNameSyntax alias && ReferenceEquals(alias.Alias, current)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsExcludedContext(SyntaxNode node)
    {
        for (SyntaxNode? current = node; current is not null; current = current.Parent)
        {
            SyntaxKind kind = current.Kind();
            if (_excludingContextKinds.Contains(kind))
            {
                return true;
            }

            if (_transparentContextKinds.Contains(kind))
            {
                continue;
            }

            return false;
        }

        return false;
    }
}
