using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Gate.Variants;

/// <summary>
/// Counts embedded statements written with braces versus omitted (family
/// <c>braces</c>, rules IDE0011, RCS1002, RCS1002FadeOut, RCS1004 and RCS1004FadeOut).
/// Considers the embedded statement of <c>if</c>, <c>else</c> (skipping
/// <c>else if</c>), <c>for</c>, <c>foreach</c>, <c>foreach</c>-var,
/// <c>while</c>, <c>do</c>, <c>using</c> (skipping stacked usings),
/// <c>lock</c> and <c>fixed</c> (skipping stacked <c>fixed</c>) statements;
/// omitted, i.e. it holds exactly one statement that is not a local
/// declaration, local function or label, and the owner is not an <c>if</c>
/// with an <c>else</c> whose single inner statement is an <c>if</c> without
/// an <c>else</c> (removing the braces would move the <c>else</c>), while
/// any other block yields no site; the site span is the keyword of the
/// owning statement or clause.
/// </summary>
public sealed class BracesCounter : VariantCounter
{
    private const string AlwaysVariant = "always";

    private const string OmittedVariant = "omitted";

    /// <summary>
    /// Initializes a new instance of the <see cref="BracesCounter"/> class.
    /// </summary>
    public BracesCounter()
        : base("braces", ["IDE0011", "RCS1002", "RCS1002FadeOut", "RCS1004", "RCS1004FadeOut"], [AlwaysVariant, OmittedVariant])
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<VariantSite> SitesOf(SyntaxNode node)
    {
        VariantSite? site = node switch
        {
            IfStatementSyntax ifStatement => CreateSite(node, ifStatement.IfKeyword, ifStatement.Statement),
            ElseClauseSyntax elseClause when elseClause.Statement is not IfStatementSyntax
                => CreateSite(node, elseClause.ElseKeyword, elseClause.Statement),
            ForStatementSyntax forStatement => CreateSite(node, forStatement.ForKeyword, forStatement.Statement),
            ForEachStatementSyntax forEachStatement
                => CreateSite(node, forEachStatement.ForEachKeyword, forEachStatement.Statement),
            ForEachVariableStatementSyntax forEachVariableStatement
                => CreateSite(node, forEachVariableStatement.ForEachKeyword, forEachVariableStatement.Statement),
            WhileStatementSyntax whileStatement => CreateSite(node, whileStatement.WhileKeyword, whileStatement.Statement),
            DoStatementSyntax doStatement => CreateSite(node, doStatement.DoKeyword, doStatement.Statement),
            UsingStatementSyntax usingStatement when usingStatement.Statement is not UsingStatementSyntax
                => CreateSite(node, usingStatement.UsingKeyword, usingStatement.Statement),
            LockStatementSyntax lockStatement => CreateSite(node, lockStatement.LockKeyword, lockStatement.Statement),
            FixedStatementSyntax fixedStatement when fixedStatement.Statement is not FixedStatementSyntax
                => CreateSite(node, fixedStatement.FixedKeyword, fixedStatement.Statement),
            _ => null,
        };
        if (site is null)
        {
            return [];
        }

        return [site.Value];
    }

    // Removing the braces of `owner`'s block would move an `else` when the
    // block's single statement ends in an `if` without an `else` (directly,
    // or as the last embedded statement of a chain: an else-if chain, or a
    // loop, using, lock, fixed or label body) and an `else` follows the
    // owner (its own, or that of an enclosing `if` the owner ends).
    private static bool WouldMoveElse(SyntaxNode owner, BlockSyntax block)
    {
        return block.Statements.Count is 1
            && EndsInElselessIf(block.Statements[0])
            && ElseFollows(owner);
    }

    private static bool EndsInElselessIf(StatementSyntax statement)
    {
        StatementSyntax? current = statement;
        while (current is not null)
        {
            if (current is IfStatementSyntax { Else: null })
            {
                return true;
            }

            current = TrailingStatement(current);
        }

        return false;
    }

    // The statement that ends `statement` when it ends in an embedded
    // statement (an `if` ends in its else branch); null for anything else.
    private static StatementSyntax? TrailingStatement(StatementSyntax statement)
    {
        return statement switch
        {
            IfStatementSyntax ifStatement => ifStatement.Else?.Statement,
            ForStatementSyntax forStatement => forStatement.Statement,
            ForEachStatementSyntax forEachStatement => forEachStatement.Statement,
            ForEachVariableStatementSyntax forEachVariableStatement => forEachVariableStatement.Statement,
            WhileStatementSyntax whileStatement => whileStatement.Statement,
            UsingStatementSyntax usingStatement => usingStatement.Statement,
            LockStatementSyntax lockStatement => lockStatement.Statement,
            FixedStatementSyntax fixedStatement => fixedStatement.Statement,
            LabeledStatementSyntax labeledStatement => labeledStatement.Statement,
            _ => null,
        };
    }

    private static bool ElseFollows(SyntaxNode owner)
    {
        if (owner is IfStatementSyntax { Else: not null })
        {
            return true;
        }

        SyntaxNode current = owner;
        while (current.Parent is SyntaxNode parent)
        {
            if (parent is IfStatementSyntax { Else: not null } ifStatement && ifStatement.Statement == current)
            {
                return true;
            }

            if (!EndsWithItsChild(parent))
            {
                return false;
            }

            current = parent;
        }

        return false;
    }

    // True when `parent` ends in its child, so an `else` after `parent` also
    // follows the child (an `if` as a whole, an else clause, or a loop,
    // using, lock, fixed or label body).
    private static bool EndsWithItsChild(SyntaxNode parent)
    {
        return parent is IfStatementSyntax
            or ElseClauseSyntax
            or ForStatementSyntax
            or ForEachStatementSyntax
            or ForEachVariableStatementSyntax
            or WhileStatementSyntax
            or UsingStatementSyntax
            or LockStatementSyntax
            or FixedStatementSyntax
            or LabeledStatementSyntax;
    }

    private static VariantSite? CreateSite(SyntaxNode owner, SyntaxToken keyword, StatementSyntax statement)
    {
        if (statement is not BlockSyntax block)
        {
            return new VariantSite(OmittedVariant, keyword.Span);
        }

        if (block.Statements.Count is not 1
            || block.Statements[0] is LocalDeclarationStatementSyntax
                or LocalFunctionStatementSyntax
                or LabeledStatementSyntax)
        {
            return null;
        }

        return WouldMoveElse(owner, block) ? null : new VariantSite(AlwaysVariant, keyword.Span);
    }
}
