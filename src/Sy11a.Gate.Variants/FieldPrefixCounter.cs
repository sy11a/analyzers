using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts private fields whose identifier starts with an underscore versus
/// those without (family <c>field-prefix</c>, rule IDE1006). Skips
/// <c>const</c> and <c>static</c> fields (static fields follow other naming
/// such as <c>s_</c>) and fields with a <c>public</c>, <c>protected</c> or
/// <c>internal</c> modifier; every other field counts as private.
/// </summary>
public sealed class FieldPrefixCounter : VariantCounter
{
    private const string NoneVariant = "none";

    private const string UnderscoreVariant = "underscore";

    /// <summary>
    /// Initializes a new instance of the <see cref="FieldPrefixCounter"/> class.
    /// </summary>
    public FieldPrefixCounter()
        : base(VariantFamilies.FieldPrefix, ["IDE1006"], [NoneVariant, UnderscoreVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        if (node is FieldDeclarationSyntax fieldDeclaration && IsPrivateField(fieldDeclaration))
        {
            return [.. fieldDeclaration.Declaration.Variables.Select(variable => CreateSite(variable))];
        }

        return [];
    }

    private static VariantSite CreateSite(VariableDeclaratorSyntax variable)
    {
        return new VariantSite(
            variable.Identifier.Text.StartsWith('_', StringComparison.Ordinal) ? UnderscoreVariant : NoneVariant,
            variable.Identifier.Span);
    }

    private static bool IsPrivateField(FieldDeclarationSyntax fieldDeclaration)
    {
        SyntaxTokenList modifiers = fieldDeclaration.Modifiers;
        if (modifiers.Any(SyntaxKind.ConstKeyword) || modifiers.Any(SyntaxKind.StaticKeyword))
        {
            return false;
        }

        return !modifiers.Any(SyntaxKind.PublicKeyword)
            && !modifiers.Any(SyntaxKind.ProtectedKeyword)
            && !modifiers.Any(SyntaxKind.InternalKeyword);
    }
}
