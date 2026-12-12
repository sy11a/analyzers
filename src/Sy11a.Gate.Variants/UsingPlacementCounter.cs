using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts <c>using</c> directives placed inside versus outside a namespace
/// (family <c>using-placement</c>, rule IDE0065). One site per
/// <c>UsingDirectiveSyntax</c>: <c>global using</c> directives are skipped
/// (they are always outside, so the rule does not apply to them), a
/// directive whose parent is a <c>BaseNamespaceDeclarationSyntax</c>
/// (block-scoped or file-scoped) is <c>inside-namespace</c>, and a
/// directive whose parent is the <c>CompilationUnitSyntax</c> is
/// <c>outside-namespace</c> only when the compilation unit's children are
/// exclusively <c>UsingDirectiveSyntax</c> and
/// <c>BaseNamespaceDeclarationSyntax</c> nodes and at least one is a
/// <c>BaseNamespaceDeclarationSyntax</c> (i.e. an <c>extern alias</c>, an
/// <c>[assembly:]</c>/<c>[module:]</c> attribute list, a type or a global
/// statement alongside the namespace makes inside impossible: no site).
/// A file with usings and no namespace yields no site, although IDE0065
/// with <c>inside_namespace</c> would report it: such files are rare and
/// have no namespace to move into. The site span is the directive's
/// <c>Name</c> span, or the whole directive when <c>Name</c> is null.
/// </summary>
public sealed class UsingPlacementCounter : VariantCounter
{
    private const string InsideNamespaceVariant = "inside-namespace";

    private const string OutsideNamespaceVariant = "outside-namespace";

    /// <summary>
    /// Initializes a new instance of the <see cref="UsingPlacementCounter"/> class.
    /// </summary>
    public UsingPlacementCounter()
        : base("using-placement", ["IDE0065"], [InsideNamespaceVariant, OutsideNamespaceVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        if (node is not UsingDirectiveSyntax usingDirective || usingDirective.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
        {
            return [];
        }

        TextSpan span = usingDirective.Name?.Span ?? usingDirective.Span;

        if (usingDirective.Parent is BaseNamespaceDeclarationSyntax)
        {
            return [new VariantSite(InsideNamespaceVariant, span)];
        }

        if (usingDirective.Parent is CompilationUnitSyntax compilationUnit
            && compilationUnit.ChildNodes().All(static child => child is UsingDirectiveSyntax or BaseNamespaceDeclarationSyntax)
            && compilationUnit.ChildNodes().Any(static child => child is BaseNamespaceDeclarationSyntax))
        {
            return [new VariantSite(OutsideNamespaceVariant, span)];
        }

        return [];
    }
}