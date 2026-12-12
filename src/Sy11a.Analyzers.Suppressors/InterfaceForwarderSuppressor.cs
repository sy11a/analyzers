using System;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Suppressors;

/// <summary>
/// Suppresses VSTHRD202 on an interface implementation or an override whose
/// body forwards one awaited call (#1275: a sync
/// prelude in front of the forwarding await is allowed since #1312): with
/// MA0214 at error the member has no other allowed shape, since its caller
/// sees only the interface, a method group is RCS1207, and padding the body is
/// a dodge. The finding stays unless both hold: the method, or for a local
/// function or lambda its containing member, is an instance method (not an
/// accessor, not declared in an interface) that implements an interface member
/// (implicitly or explicitly) or overrides a base member; and the body is
/// zero or more statements that hold no await, followed by exactly one await
/// of one invocation, optionally with Task or ValueTask ConfigureAwait on that
/// invocation, as an expression body or a block, whose receiver chain and
/// arguments are only names, member access, literals, <c>default</c> and
/// <c>nameof</c>. Every other VSTHRD202 shape keeps the finding, and MA0214 is
/// never touched.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InterfaceForwarderSuppressor : PolicySuppressor<CSharpSyntaxNode>
{
    private const string ConfigureAwaitName = "ConfigureAwait";

    private const string NameofName = "nameof";

    private static readonly SuppressionDescriptor _rule = new(
        id: "SYS0005",
        suppressedDiagnosticId: "VSTHRD202",
        justification: "an interface implementation or override that forwards one awaited call has no shape allowed by both VSTHRD202 and MA0214; see Sy11a.Analyzers issue #1275 and issue #1312");

    /// <summary>
    /// Creates the SYS0005 suppressor.
    /// </summary>
    public InterfaceForwarderSuppressor()
        : base(_rule)
    {
    }

    // The nearest method, local function or lambda around the finding
    // decides: its body must be the one forwarding await, and the member
    // that owns it must be an instance method that implements an interface
    // member or overrides one.
    private protected override Func<SuppressionCandidate<CSharpSyntaxNode>, bool>? CreateFilter(SuppressionAnalysisContext context)
    {
        INamedTypeSymbol?[] awaitables =
        [
            SuppressorDiagnostics.ForeignType(context.Compilation, "System.Threading.Tasks.Task"),
            SuppressorDiagnostics.ForeignType(context.Compilation, "System.Threading.Tasks.Task`1"),
            SuppressorDiagnostics.ForeignType(context.Compilation, "System.Threading.Tasks.ValueTask"),
            SuppressorDiagnostics.ForeignType(context.Compilation, "System.Threading.Tasks.ValueTask`1"),
        ];

        return candidate => NearestFunction(candidate.Node) is { } function
            && BodyExpression(function) is { } body
            && IsForwardingAwait(body, candidate.Model, awaitables, context.CancellationToken)
            && OwningMember(FunctionSymbol(candidate.Model, function, context.CancellationToken)) is { } member
            && IsCarvedOutMember(member);
    }

    private static SyntaxNode? NearestFunction(SyntaxNode node)
    {
        for (SyntaxNode? current = node; current is not null; current = current.Parent)
        {
            if (current is MethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
            {
                return current;
            }
        }

        return null;
    }

    // A method or local function declares its symbol; a lambda binds to it.
    private static ISymbol? FunctionSymbol(SemanticModel model, SyntaxNode function, CancellationToken cancellationToken)
    {
        return function is AnonymousFunctionExpressionSyntax
            ? model.GetSymbolInfo(function, cancellationToken).Symbol
            : model.GetDeclaredSymbol(function, cancellationToken);
    }

    // A local function or lambda is judged by the member that contains it:
    // the walk climbs past every enclosing local function and lambda.
    private static IMethodSymbol? OwningMember(ISymbol? symbol)
    {
        for (ISymbol? current = symbol; current is not null; current = current.ContainingSymbol)
        {
            if (current is not IMethodSymbol method)
            {
                return null;
            }

            if (method.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction))
            {
                return method;
            }
        }

        return null;
    }

    // Only an ordinary instance method of a class, struct or record: a static
    // method (a static abstract or virtual interface member included), an
    // accessor and any member declared in an interface keep the finding.
    private static bool IsCarvedOutMember(IMethodSymbol method)
    {
        return !method.IsStatic
            && method.MethodKind is MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation
            && method.ContainingType is { TypeKind: not TypeKind.Interface }
            && ImplementsOrOverrides(method);
    }

    private static bool ImplementsOrOverrides(IMethodSymbol method)
    {
        if (method.IsOverride || !method.ExplicitInterfaceImplementations.IsEmpty)
        {
            return true;
        }

        INamedTypeSymbol type = method.ContainingType;
        foreach (INamedTypeSymbol contract in type.AllInterfaces)
        {
            foreach (ISymbol member in contract.GetMembers())
            {
                if (member is IMethodSymbol
                    && SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), method))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // The forwarding expression the body consists of: an expression body, or
    // the last statement of a block whose earlier statements are a sync
    // prelude.
    private static ExpressionSyntax? BodyExpression(SyntaxNode function)
    {
        (BlockSyntax? block, ExpressionSyntax? expression) = function switch
        {
            MethodDeclarationSyntax method => (method.Body, method.ExpressionBody?.Expression),
            LocalFunctionStatementSyntax local => (local.Body, local.ExpressionBody?.Expression),
            AnonymousFunctionExpressionSyntax lambda => (lambda.Block, lambda.ExpressionBody),
            _ => (null, null),
        };

        return expression ?? FinalStatementExpression(block);
    }

    // The last statement of the block is the forwarding one; the earlier ones
    // must all be a sync prelude, or the body forwards more than one call.
    private static ExpressionSyntax? FinalStatementExpression(BlockSyntax? block)
    {
        if (block is not { Statements.Count: > 0 })
        {
            return null;
        }

        for (int index = 0; index < block.Statements.Count - 1; index++)
        {
            if (!IsSyncPrelude(block.Statements[index]))
            {
                return null;
            }
        }

        return block.Statements[block.Statements.Count - 1] switch
        {
            ReturnStatementSyntax { Expression: { } returned } => returned,
            ExpressionStatementSyntax statement => statement.Expression,
            _ => null,
        };
    }

    // A prelude statement holds no await: no await expression anywhere in it
    // (a nested lambda or local function included), no await foreach, await
    // using or await using declaration, no yield, and none of the statements
    // that scope, guard or hide the block the forwarding await sits in: a
    // using declaration or statement, a lock or a try would keep the final
    // await inside their scope, a local function would hide work.
    private static bool IsSyncPrelude(StatementSyntax statement)
    {
        if (statement is LocalFunctionStatementSyntax
            or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }
            or TryStatementSyntax
            or UsingStatementSyntax
            or LockStatementSyntax
            or FixedStatementSyntax
            or CheckedStatementSyntax
            or UnsafeStatementSyntax
            or LabeledStatementSyntax)
        {
            return false;
        }

        foreach (SyntaxNode node in statement.DescendantNodesAndSelf())
        {
            if (node is AwaitExpressionSyntax
                or YieldStatementSyntax
                or CommonForEachStatementSyntax { AwaitKeyword.RawKind: not 0 }
                or UsingStatementSyntax { AwaitKeyword.RawKind: not 0 }
                or LocalDeclarationStatementSyntax { AwaitKeyword.RawKind: not 0 })
            {
                return false;
            }
        }

        return true;
    }

    // One await of one invocation: the awaited operand is the call, or a
    // Task or ValueTask ConfigureAwait whose receiver is the call. Any other
    // ConfigureAwait, by name, keeps the finding: on a field or property it
    // awaits no invocation, and an extension or user method is not a wrapper.
    private static bool IsForwardingAwait(ExpressionSyntax expression, SemanticModel model, INamedTypeSymbol?[] awaitables, CancellationToken cancellationToken)
    {
        if (expression is not AwaitExpressionSyntax { Expression: InvocationExpressionSyntax awaited })
        {
            return false;
        }

        if (!string.Equals(InvokedName(awaited)?.Identifier.ValueText, ConfigureAwaitName, StringComparison.Ordinal))
        {
            return IsSimpleCall(awaited, model, cancellationToken);
        }

        return awaited.Expression is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax forwarded } access
            && access.IsKind(SyntaxKind.SimpleMemberAccessExpression)
            && IsTaskConfigureAwait(awaited, model, awaitables, cancellationToken)
            && HasSimpleArguments(awaited.ArgumentList, model, cancellationToken)
            && IsSimpleCall(forwarded, model, cancellationToken);
    }

    private static SimpleNameSyntax? InvokedName(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression switch
        {
            SimpleNameSyntax name => name,
            MemberAccessExpressionSyntax access => access.Name,
            _ => null,
        };
    }

    private static bool IsTaskConfigureAwait(InvocationExpressionSyntax invocation, SemanticModel model, INamedTypeSymbol?[] awaitables, CancellationToken cancellationToken)
    {
        return model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol { IsStatic: false, ReducedFrom: null } method
            && string.Equals(method.Name, ConfigureAwaitName, StringComparison.Ordinal)
            && SuppressorDiagnostics.IsAnyOf(method.ContainingType.OriginalDefinition, awaitables);
    }

    // Fail closed: the receiver chain and every argument are simple nodes
    // only; anything else (creation, assignment, increment, throw, switch,
    // conditional, indexer, cast, call, await, lambda, interpolation) is
    // extra work and keeps the finding.
    private static bool IsSimpleCall(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        return IsSimpleReceiver(invocation.Expression)
            && HasSimpleArguments(invocation.ArgumentList, model, cancellationToken);
    }

    // A name, this, base, or member access whose left side is one of those.
    private static bool IsSimpleReceiver(ExpressionSyntax expression)
    {
        return expression switch
        {
            SimpleNameSyntax or ThisExpressionSyntax or BaseExpressionSyntax => true,
            MemberAccessExpressionSyntax access => access.IsKind(SyntaxKind.SimpleMemberAccessExpression)
                && IsSimpleReceiver(access.Expression),
            _ => false,
        };
    }

    // A name or ref/out keyword on an argument is only a wrapper; its value
    // must be a simple receiver, a literal, default or nameof.
    private static bool HasSimpleArguments(ArgumentListSyntax arguments, SemanticModel model, CancellationToken cancellationToken)
    {
        foreach (ArgumentSyntax argument in arguments.Arguments)
        {
            if (!IsSimpleValue(argument.Expression, model, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSimpleValue(ExpressionSyntax expression, SemanticModel model, CancellationToken cancellationToken)
    {
        return expression switch
        {
            LiteralExpressionSyntax or DefaultExpressionSyntax => true,
            InvocationExpressionSyntax invocation => IsNameof(invocation, model, cancellationToken),
            _ => IsSimpleReceiver(expression),
        };
    }

    // nameof parses as an invocation; only the real operator is a constant.
    private static bool IsNameof(InvocationExpressionSyntax invocation, SemanticModel model, CancellationToken cancellationToken)
    {
        return invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: NameofName }
            && model.GetConstantValue(invocation, cancellationToken).HasValue;
    }
}
