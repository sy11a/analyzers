using System;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Sy11a.Analyzers.Suppressors;

/// <summary>
/// Suppresses CA1862 in a lambda that a query provider binds: an EF Core
/// IQueryable predicate is translated into SQL, and a query provider cannot
/// translate the StringComparison overload of Contains, so the finding there is
/// noise. The match is on the lambda's own conversion
/// to Expression&lt;&gt;, never on a name or a path: the same call in an
/// in-memory Func&lt;&gt; lambda, or outside a lambda, keeps CA1862.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExpressionTreeComparisonSuppressor : PolicySuppressor<AnonymousFunctionExpressionSyntax>
{
    private const string ExpressionMetadataName = "System.Linq.Expressions.Expression`1";

    private static readonly SuppressionDescriptor _rule = new(
        id: "SYS0004",
        suppressedDiagnosticId: "CA1862",
        justification: "a lambda bound for a query provider cannot translate the StringComparison overload into SQL, so CA1862 there is noise; see Sy11a.Analyzers decision 0005");

    /// <summary>
    /// Creates the SYS0004 suppressor.
    /// </summary>
    public ExpressionTreeComparisonSuppressor()
        : base(_rule)
    {
    }

    // The nearest anonymous function around the finding decides: a lambda
    // that converts to Expression<> is bound for a query provider, and the
    // same call in a Func<> lambda, or outside a lambda, keeps CA1862. A
    // local function is not an anonymous function at all.
    private protected override Func<SuppressionCandidate<AnonymousFunctionExpressionSyntax>, bool>? CreateFilter(SuppressionAnalysisContext context)
    {
        // The Expression<> type of another assembly: a type of the compilation
        // under analysis, or a type declared in source, is refused, and then
        // nothing is suppressed.
        INamedTypeSymbol? expression = SuppressorDiagnostics.ForeignType(context.Compilation, ExpressionMetadataName);
        if (expression is null)
        {
            return null;
        }

        return candidate => ConvertsToExpression(candidate.Model, candidate.Node, expression, context.CancellationToken)
            || ConvertsAround(candidate.Model, candidate.Node, expression, context.CancellationToken);
    }

    // The semantic model names the conversion in the converted type of the
    // lambda: Expression<Func<...>> when a query provider binds it, and the
    // plain delegate when the lambda runs in memory.
    private static bool ConvertsToExpression(
        SemanticModel model,
        AnonymousFunctionExpressionSyntax lambda,
        INamedTypeSymbol expression,
        CancellationToken cancellationToken)
    {
        ITypeSymbol? converted = model.GetTypeInfo(lambda, cancellationToken).ConvertedType;
        return converted is INamedTypeSymbol named
            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, expression);
    }

    // The second way to see the same conversion: the operation tree shows it
    // around the lambda, also for a lambda whose converted type the semantic
    // model does not name. The walk stops at the enclosing lambda, so a nested
    // lambda inside an expression tree is judged on its own conversion, not on
    // the outer one.
    private static bool ConvertsAround(
        SemanticModel model,
        AnonymousFunctionExpressionSyntax lambda,
        INamedTypeSymbol expression,
        CancellationToken cancellationToken)
    {
        if (model.GetOperation(lambda, cancellationToken) is not IAnonymousFunctionOperation function)
        {
            return false;
        }

        for (IOperation? current = function.Parent; current is not null; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation)
            {
                return false;
            }

            if (TargetsExpression(current, function, expression))
            {
                return true;
            }
        }

        return false;
    }

    // The conversion that binds the lambda to the expression tree: the
    // conversion around the lambda, or the argument the lambda is passed as.
    // An argument carries no type of its own, so its parameter names the
    // type, and the argument counts only when the lambda is its own value:
    // a call that returns an expression tree does not bind the lambda to it.
    private static bool TargetsExpression(
        IOperation operation,
        IAnonymousFunctionOperation function,
        INamedTypeSymbol expression)
    {
        return operation switch
        {
            IConversionOperation conversion => IsExpression(conversion.Type, expression)
                && CarriesLambda(conversion, function),
            IArgumentOperation argument => IsExpression(argument.Parameter?.Type, expression)
                && CarriesLambda(argument.Value, function),
            _ => false,
        };
    }

    // The lambda itself, or the conversion that wraps it. A call whose result
    // is an expression tree carries no lambda of its own.
    private static bool CarriesLambda(IOperation operation, IAnonymousFunctionOperation function)
    {
        if (operation is IAnonymousFunctionOperation other)
        {
            return SymbolEqualityComparer.Default.Equals(other.Symbol, function.Symbol);
        }

        return operation is IConversionOperation conversion
            && conversion.Operand is { } operand
            && CarriesLambda(operand, function);
    }

    private static bool IsExpression(ITypeSymbol? type, INamedTypeSymbol expression)
    {
        return type is INamedTypeSymbol named
            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, expression);
    }
}
