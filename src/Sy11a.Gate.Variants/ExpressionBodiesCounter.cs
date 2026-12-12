using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts members written with an expression body versus a block body that is
/// convertible to one (family <c>expression-bodies</c>, rule RCS1016).
/// Considers methods, local functions, operators, conversion operators and
/// get-only properties and indexers. A block body counts when it holds
/// exactly one <c>return</c> with an expression, <c>throw</c> or expression
/// statement; abstract, extern and auto-implemented members and members
/// without a body are skipped.
/// </summary>
public sealed class ExpressionBodiesCounter : VariantCounter
{
    private const string BlockVariant = "block";

    private const string ExpressionVariant = "expression";

    /// <summary>
    /// Initializes a new instance of the <see cref="ExpressionBodiesCounter"/> class.
    /// </summary>
    public ExpressionBodiesCounter()
        : base("expression-bodies", ["RCS1016"], [BlockVariant, ExpressionVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        VariantSite? site = node switch
        {
            MethodDeclarationSyntax method
                => CreateSite(method.Identifier, method.Body, method.ExpressionBody),
            LocalFunctionStatementSyntax localFunction
                => CreateSite(localFunction.Identifier, localFunction.Body, localFunction.ExpressionBody),
            OperatorDeclarationSyntax operatorDeclaration
                => CreateSite(operatorDeclaration.OperatorToken, operatorDeclaration.Body, operatorDeclaration.ExpressionBody),
            ConversionOperatorDeclarationSyntax conversionOperator
                => CreateSite(
                    conversionOperator.ImplicitOrExplicitKeyword,
                    conversionOperator.Body,
                    conversionOperator.ExpressionBody),
            PropertyDeclarationSyntax property
                => CreateSite(property.Identifier, property.ExpressionBody, property.AccessorList),
            IndexerDeclarationSyntax indexer
                => CreateSite(indexer.ThisKeyword, indexer.ExpressionBody, indexer.AccessorList),
            _ => null,
        };
        if (site is null)
        {
            return [];
        }

        return [site.Value];
    }

    private static VariantSite? CreateSite(
        SyntaxToken keyword,
        BlockSyntax? body,
        ArrowExpressionClauseSyntax? expressionBody)
    {
        if (expressionBody is not null)
        {
            return new VariantSite(ExpressionVariant, keyword.Span);
        }

        return IsSingleConvertibleStatement(body)
            ? new VariantSite(BlockVariant, keyword.Span)
            : null;
    }

    private static VariantSite? CreateSite(
        SyntaxToken keyword,
        ArrowExpressionClauseSyntax? expressionBody,
        AccessorListSyntax? accessorList)
    {
        if (expressionBody is not null)
        {
            return new VariantSite(ExpressionVariant, keyword.Span);
        }

        if (accessorList is null)
        {
            return null;
        }

        if (accessorList.Accessors.Count is not 1)
        {
            return null;
        }

        AccessorDeclarationSyntax getAccessor = accessorList.Accessors[0];
        if (!getAccessor.IsKind(SyntaxKind.GetAccessorDeclaration))
        {
            return null;
        }

        if (getAccessor.ExpressionBody is not null)
        {
            return new VariantSite(ExpressionVariant, keyword.Span);
        }

        return IsSingleConvertibleStatement(getAccessor.Body)
            ? new VariantSite(BlockVariant, keyword.Span)
            : null;
    }

    private static bool IsSingleConvertibleStatement(BlockSyntax? body)
    {
        if (body is null)
        {
            return false;
        }

        if (body.Statements.Count is not 1)
        {
            return false;
        }

        StatementSyntax statement = body.Statements[0];
        return (statement is ReturnStatementSyntax returnStatement && returnStatement.Expression is not null)
            || statement is ThrowStatementSyntax
            || statement is ExpressionStatementSyntax;
    }
}
