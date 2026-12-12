using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts block-scoped versus file-scoped namespaces (family
/// <c>namespace-style</c>, rule IDE0161). A block-scoped namespace counts
/// only when file-scoped is syntactically possible: it is the compilation
/// unit's only member, contains no nested namespace, and the language
/// version is C# 10 or later. Nested block namespaces are skipped, and a
/// file with none of either yields no site.
/// </summary>
public sealed class NamespaceStyleCounter : VariantCounter
{
    private const string BlockScopedVariant = "block-scoped";

    private const string FileScopedVariant = "file-scoped";

    /// <summary>
    /// Initializes a new instance of the <see cref="NamespaceStyleCounter"/> class.
    /// </summary>
    public NamespaceStyleCounter()
        : base("namespace-style", ["IDE0161"], [BlockScopedVariant, FileScopedVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        if (node is FileScopedNamespaceDeclarationSyntax fileScoped)
        {
            return [new VariantSite(FileScopedVariant, fileScoped.Name.Span)];
        }

        if (node is NamespaceDeclarationSyntax blockScoped
            && blockScoped.Parent is CompilationUnitSyntax compilationUnit
            && compilationUnit.Members.Count is 1
            && !blockScoped.Members.OfType<BaseNamespaceDeclarationSyntax>().Any()
            && node.SyntaxTree.Options is CSharpParseOptions { LanguageVersion: >= LanguageVersion.CSharp10 })
        {
            return [new VariantSite(BlockScopedVariant, blockScoped.Name.Span)];
        }

        return [];
    }
}
