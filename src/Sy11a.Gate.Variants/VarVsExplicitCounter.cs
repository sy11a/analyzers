using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts <c>var</c> versus explicit types on local declarations (family
/// <c>var-vs-explicit</c>, rules IDE0007 and IDE0008). <c>foreach</c> statements are not
/// counted at all: an explicit <c>foreach</c> type is common because an
/// implicit cast is involved, so no site is emitted for any
/// <c>ForEachStatementSyntax</c>.
/// Counts only sites where both variants are syntactically possible: a
/// local counts only when its initializer shows a type (an object
/// creation, a cast, an <c>as</c> expression, an array creation, or a
/// string/char/bool/int literal without a suffix), an explicit type only
/// when the shown type matches the declared one, so <c>var</c> would keep
/// that type; an anonymous object initializer is skipped because
/// <c>var</c> is required.
/// Also skips locals that are <c>const</c>, declare more than one variable,
/// or whose initializer <c>var</c> cannot take (no initializer, <c>null</c>
/// or <c>default</c> literal, implicit <c>new()</c>, collection expression,
/// lambda or anonymous method, <c>stackalloc</c>).
/// </summary>
public sealed class VarVsExplicitCounter : VariantCounter
{
    private const string ExplicitVariant = "explicit";

    private const string VarVariant = "var";

    /// <summary>
    /// Initializes a new instance of the <see cref="VarVsExplicitCounter"/> class.
    /// </summary>
    public VarVsExplicitCounter()
        : base("var-vs-explicit", ["IDE0007", "IDE0008"], [ExplicitVariant, VarVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        if (node is LocalDeclarationStatementSyntax statement)
        {
            VariantSite? site = GetLocalDeclarationSite(statement);
            if (site is null)
            {
                return [];
            }

            return [site.Value];
        }

        return [];
    }

    private static VariantSite? GetLocalDeclarationSite(LocalDeclarationStatementSyntax statement)
    {
        if (statement.IsConst)
        {
            return null;
        }

        VariableDeclarationSyntax declaration = statement.Declaration;
        if (declaration.Variables.Count is not 1)
        {
            return null;
        }

        EqualsValueClauseSyntax? initializer = declaration.Variables[0].Initializer;
        if (initializer is null || initializer.Value is AnonymousObjectCreationExpressionSyntax)
        {
            return null;
        }

        if (IsVarType(declaration.Type))
        {
            return CannotUseVar(initializer.Value) || !InitializerShowsType(initializer.Value, declared: null)
                ? null
                : new VariantSite(VarVariant, declaration.Type.Span);
        }

        if (IsKeywordValueTypeAnnotation(GetUnwrappedType(declaration.Type)))
        {
            return null;
        }

        return InitializerShowsType(initializer.Value, GetDeclaredTypeToCompare(declaration.Type))
            ? new VariantSite(ExplicitVariant, declaration.Type.Span)
            : null;
    }

    private static bool CannotUseVar(ExpressionSyntax value)
    {
        return (value is LiteralExpressionSyntax literal
                && (literal.IsKind(SyntaxKind.NullLiteralExpression)
                    || literal.IsKind(SyntaxKind.DefaultLiteralExpression)))
            || value is ImplicitObjectCreationExpressionSyntax
            || value is CollectionExpressionSyntax
            || value is LambdaExpressionSyntax
            || value is AnonymousMethodExpressionSyntax
            || value is StackAllocArrayCreationExpressionSyntax
            || value is ImplicitStackAllocArrayCreationExpressionSyntax;
    }

    private static bool InitializerShowsType(ExpressionSyntax value, TypeSyntax? declared)
    {
        return value switch
        {
            ObjectCreationExpressionSyntax creation => ShownMatchesDeclared(creation.Type, declared),
            CastExpressionSyntax cast => ShownMatchesDeclared(cast.Type, declared),
            BinaryExpressionSyntax asExpression when asExpression.IsKind(SyntaxKind.AsExpression) =>
                asExpression.Right is TypeSyntax rightType && ShownMatchesDeclared(rightType, declared),
            ArrayCreationExpressionSyntax arrayCreation => ArrayCreationShowsType(arrayCreation, declared),
            LiteralExpressionSyntax literal => LiteralShowsType(literal, declared),
            _ => false,
        };
    }

    private static bool ShownMatchesDeclared(TypeSyntax shown, TypeSyntax? declared)
        => declared is null || TypesAreEquivalent(shown, declared);

    private static bool ArrayCreationShowsType(ArrayCreationExpressionSyntax arrayCreation, TypeSyntax? declared)
    {
        if (declared is null)
        {
            return true;
        }

        return declared is ArrayTypeSyntax declaredArray
            && ShownMatchesDeclared(arrayCreation.Type.ElementType, declaredArray.ElementType)
            && RanksAreEquivalent(arrayCreation.Type, declaredArray);
    }

    private static bool RanksAreEquivalent(ArrayTypeSyntax shown, ArrayTypeSyntax declared)
    {
        if (shown.RankSpecifiers.Count != declared.RankSpecifiers.Count)
        {
            return false;
        }

        for (int i = 0; i < shown.RankSpecifiers.Count; i++)
        {
            if (shown.RankSpecifiers[i].Rank != declared.RankSpecifiers[i].Rank)
            {
                return false;
            }
        }

        return true;
    }

    private static bool LiteralShowsType(LiteralExpressionSyntax literal, TypeSyntax? declared)
    {
        if (declared is null)
        {
            return literal.IsKind(SyntaxKind.StringLiteralExpression)
                || literal.IsKind(SyntaxKind.CharacterLiteralExpression)
                || literal.IsKind(SyntaxKind.TrueLiteralExpression)
                || literal.IsKind(SyntaxKind.FalseLiteralExpression)
                || (literal.IsKind(SyntaxKind.NumericLiteralExpression) && literal.Token.Value is int);
        }

        return LiteralMatchesType(literal, declared);
    }

    private static bool LiteralMatchesType(LiteralExpressionSyntax literal, TypeSyntax type)
    {
        return (literal.IsKind(SyntaxKind.StringLiteralExpression)
                && IsPredefinedType(type, SyntaxKind.StringKeyword))
            || (literal.IsKind(SyntaxKind.NumericLiteralExpression)
                && literal.Token.Value is int
                && IsPredefinedType(type, SyntaxKind.IntKeyword))
            || ((literal.IsKind(SyntaxKind.TrueLiteralExpression)
                    || literal.IsKind(SyntaxKind.FalseLiteralExpression))
                && IsPredefinedType(type, SyntaxKind.BoolKeyword))
            || (literal.IsKind(SyntaxKind.CharacterLiteralExpression)
                && IsPredefinedType(type, SyntaxKind.CharKeyword));
    }

    private static bool IsPredefinedType(TypeSyntax type, SyntaxKind keyword)
        => type is PredefinedTypeSyntax predefined && predefined.Keyword.IsKind(keyword);

    private static bool TypesAreEquivalent(TypeSyntax left, TypeSyntax right)
    {
        return SyntaxFactory.AreEquivalent(left, right)
            || string.Concat(left.ToString().Where(c => !char.IsWhiteSpace(c))).Equals(
                string.Concat(right.ToString().Where(c => !char.IsWhiteSpace(c))),
                StringComparison.Ordinal);
    }

    private static TypeSyntax GetUnwrappedType(TypeSyntax type)
    {
        while (type is RefTypeSyntax or ScopedTypeSyntax)
        {
            type = type switch
            {
                RefTypeSyntax refType => refType.Type,
                ScopedTypeSyntax scopedType => scopedType.Type,
                _ => type,
            };
        }

        return type;
    }

    // A nullable annotation is dropped before the comparison (`Foo? f = new
    // Foo()` is the explicit form of `var f = new Foo()`). A nullable value
    // type spelled with a keyword (`int? n = 1`) is no site: `var` would give
    // it another type. A nullable user struct cannot be told apart by syntax.
    private static bool IsKeywordValueTypeAnnotation(TypeSyntax type)
    {
        return type is NullableTypeSyntax { ElementType: PredefinedTypeSyntax predefined }
            && !predefined.Keyword.IsKind(SyntaxKind.StringKeyword)
            && !predefined.Keyword.IsKind(SyntaxKind.ObjectKeyword);
    }

    private static TypeSyntax GetDeclaredTypeToCompare(TypeSyntax type)
    {
        TypeSyntax unwrapped = GetUnwrappedType(type);
        return unwrapped is NullableTypeSyntax nullable ? nullable.ElementType : unwrapped;
    }

    private static bool IsVarType(TypeSyntax type)
        => GetUnwrappedType(type) is IdentifierNameSyntax { IsVar: true };
}
