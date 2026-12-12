using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts predefined types written as a keyword versus as the framework type of
/// <c>System</c> (family <c>predefined-types</c>, rule RCS1013). A
/// <c>predefined</c> site is any <c>PredefinedTypeSyntax</c> but <c>void</c>;
/// a <c>framework</c> site is an <c>IdentifierNameSyntax</c> without type
/// arguments whose name is one of the framework type names (no
/// <c>IntPtr</c>/<c>UIntPtr</c>: their keyword depends on the language version).
/// Left-of-member-access sites count, e.g. <c>Int32.Parse(s)</c> and
/// <c>String.Empty</c>; type-only contexts count (declarations, <c>typeof</c>,
/// generic arguments, base lists, ...); a qualified name or member access
/// whose name is the framework type and whose left side is exactly
/// <c>System</c> or <c>global::System</c> spans the parent. Nothing inside a
/// <c>using</c> directive or a <c>nameof(...)</c> argument counts. Structured
/// trivia such as XML doc <c>cref</c> is not visited; a user type named like
/// a framework type is miscounted as a <c>framework</c> site.
/// </summary>
public sealed class PredefinedTypesCounter : VariantCounter
{
    private const string FrameworkVariant = "framework";

    private const string PredefinedVariant = "predefined";

    private const string NameofName = "nameof";

    private const string SystemName = "System";

    private static bool IsFrameworkName(string name)
    {
        return name is "Boolean"
            or "Byte"
            or "SByte"
            or "Char"
            or "Decimal"
            or "Double"
            or "Single"
            or "Int16"
            or "UInt16"
            or "Int32"
            or "UInt32"
            or "Int64"
            or "UInt64"
            or "Object"
            or "String";
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PredefinedTypesCounter"/> class.
    /// </summary>
    public PredefinedTypesCounter()
        : base("predefined-types", ["RCS1013"], [FrameworkVariant, PredefinedVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        if (node is PredefinedTypeSyntax predefined
            && !predefined.Keyword.IsKind(SyntaxKind.VoidKeyword)
            && !IsSkippedByContext(predefined))
        {
            return [new VariantSite(PredefinedVariant, predefined.Span)];
        }

        if (node is IdentifierNameSyntax identifier)
        {
            VariantSite? site = GetFrameworkSite(identifier);
            if (site is null)
            {
                return [];
            }

            return [site.Value];
        }

        return [];
    }

    private static VariantSite? GetFrameworkSite(IdentifierNameSyntax identifier)
    {
        if (!IsFrameworkName(identifier.Identifier.ValueText)
            || IsSkippedByContext(identifier))
        {
            return null;
        }

        SyntaxNode? parent = identifier.Parent;
        if (parent is QualifiedNameSyntax qualifiedName && qualifiedName.Right == identifier)
        {
            return GetQualifiedSite(qualifiedName, identifier);
        }

        if (parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Name == identifier)
        {
            return GetQualifiedSite(memberAccess, identifier);
        }

        if (!SyntaxFacts.IsInTypeOnlyContext(identifier)
            && !(parent is MemberAccessExpressionSyntax m && m.Expression == identifier))
        {
            return null;
        }

        return new VariantSite(FrameworkVariant, identifier.Span);
    }

    private static VariantSite? GetQualifiedSite(SyntaxNode parent, IdentifierNameSyntax identifier)
    {
        SyntaxNode? left = parent switch
        {
            QualifiedNameSyntax qualifiedName when qualifiedName.Right == identifier => qualifiedName.Left,
            MemberAccessExpressionSyntax memberAccess when memberAccess.Name == identifier => memberAccess.Expression,
            _ => null,
        };

        return IsSystemQualifier(left) ? new VariantSite(FrameworkVariant, parent.Span) : null;
    }

    private static bool IsSystemQualifier(SyntaxNode? left)
    {
        return left switch
        {
            IdentifierNameSyntax identifier
                => string.Equals(identifier.Identifier.ValueText, SystemName, StringComparison.Ordinal),
            AliasQualifiedNameSyntax alias
                => alias.Alias.Identifier.IsKind(SyntaxKind.GlobalKeyword)
                    && alias.Name is IdentifierNameSyntax qualifier
                    && string.Equals(qualifier.Identifier.ValueText, SystemName, StringComparison.Ordinal),
            _ => false,
        };
    }

    private static bool IsSkippedByContext(SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (ancestor is UsingDirectiveSyntax)
            {
                return true;
            }

            if (ancestor is InvocationExpressionSyntax invocation && IsNameofInvocation(invocation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNameofInvocation(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression is IdentifierNameSyntax callee
            && string.Equals(callee.Identifier.ValueText, NameofName, StringComparison.Ordinal)
            && invocation.ArgumentList.Arguments.Count is 1;
    }
}
