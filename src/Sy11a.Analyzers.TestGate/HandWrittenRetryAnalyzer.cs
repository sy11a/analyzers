using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Sy11a.Analyzers.TestGate;

// SYT0008 (R-005): in a test project or test support, a loop that runs an action again
// after it failed - the hand-written retry that hides flakiness. Reported shapes: a try
// in the body whose catch neither rethrows nor leaves the loop around a call that does
// not depend on the loop's iteration variable, or a catch filter that reads the loop's
// attempt counter or a condition local (i); a call that the body uses to re-assign the
// local the loop condition tests, where the same call also assigned it before the loop -
// the `cache = await EvaluateAsync(...)` re-run (ii); an invocation of a
// delegate-typed parameter of the containing method (iii); and a call to a method,
// local function or lambda declared in the same compilation whose own body holds the
// swallow - the callee's own action is the swallow: a try that is a statement of its
// body, around a call, whose catch hides a failure that is not a cancellation. One level
// only, metadata callees are not followed, and the message names the callee (iv). A body
// that consumes the result of the re-run it matches - reads the local that re-run
// assigns - makes progress on what it read, so it is a progress loop, not a retry, and
// is not reported (ii); every candidate of the condition is judged, so a progress local
// beside a retry flag does not hide the retry (ii). A body of reads,
// Task.Delay/Thread.Sleep and break/return is polling and is clean, as is a catch that
// rethrows or leaves the loop. A call that reads the iteration variable,
// directly or through a local the body derives from it, works a different item each
// round, so a catch around it is per-item handling, not a retry.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HandWrittenRetryAnalyzer : DiagnosticAnalyzer
{
    // What a callee's body hides: a failure swallowed outright, or a failure turned
    // into `return false`, which swallows only where the loop goes on after a false.
    [Flags]
    private enum SwallowKind
    {
        None = 0,
        Failure = 1 << 0,
        FalseResult = 1 << 1,
    }

    // One descriptor for the id: the inline swallow and the callee swallow are
    // two shapes of the same rule, and a second descriptor with the same id
    // would take both under one id-based suppression while the catalog keeps a
    // single row for the id. The message carries the callee clause when the
    // swallow sits in a callee - `that 'Attempt' swallows` - and an empty
    // clause when the swallow sits inline in the loop body. The
    // `CompilationEnd` tag stays on the one descriptor: the callee verdict is
    // taken while the callee's body is in hand and looked up at the
    // compilation end, where the map of the declared bodies' verdicts is
    // complete. The tag covers the inline shape too - its verdict is taken
    // while the loop is walked, but a diagnostic that carries the tag surfaces
    // only in a full-solution analysis, so the inline shape no longer shows up
    // in the editor.
    private static readonly DiagnosticDescriptor _retryRule = TestGateRule.Create(
        id: "SYT0008",
        title: "Test loop retries a failing action by hand",
        messageFormat: "This {0} loop runs the action again after a failure{1}. Fix: remove the cause of the failure or poll only reads, and let sy11a-test rerun a failed medium or large test (R-075); a small test is never retried, so fix its cause.",
        description: "In a test project or test support, a loop that runs an action again after it failed: a try in the loop body whose catch neither rethrows nor leaves the loop, a catch filter that reads the loop's attempt counter, a re-run of the call the loop condition tests, an invocation of a delegate-typed parameter, or a call to a callee declared in the same compilation whose own body swallows the failure. A hand-written retry hides the flakiness the test should expose: the ban is R-005, and only sy11a-test reruns a failed medium or large test (R-075), never a small one.",
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [_retryRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        TestScope.RegisterCompilationStartAction(context, static startContext =>
        {
            // The verdict of every body declared in this compilation, keyed by
            // its method: whether the body holds the swallow the (iv) arm
            // reports. The (iv) walk consults the map instead of a semantic
            // model, so a metadata callee is a miss by construction. The
            // verdict is a property of the body alone, so it is taken while
            // the body is in hand and only the verdict is kept: the operation
            // tree of a body is not held until the compilation ends, and the
            // symbol the key is the compilation's own. The compiler walks the
            // trees in source order, so the map is only complete at the
            // compilation end: the candidates are collected first and judged
            // there, and the verdict is the same whatever order the callee and
            // the loop are declared in.
            ConcurrentDictionary<IMethodSymbol, SwallowKind> swallowVerdicts = new(SymbolEqualityComparer.Default);

            // The loops whose body calls a callee that may swallow: where the
            // diagnostic goes, the keyword the message names and the callees
            // to judge at the compilation end. The loop's operation tree is not
            // kept either - the message needs the location and the keyword,
            // and both are read while the loop is in hand.
            ConcurrentQueue<(Location Location, string Keyword, IReadOnlyList<(IMethodSymbol Method, bool FalseContinues)> Callees)> deferredLoops = new();

            startContext.RegisterOperationAction(
                operationContext => CollectDeclaredBody(operationContext, swallowVerdicts),
                OperationKind.MethodBodyOperation,
                OperationKind.AnonymousFunction,
                OperationKind.LocalFunction);

            startContext.RegisterOperationAction(
                operationContext => AnalyzeLoop(operationContext, deferredLoops),
                OperationKind.Loop);

            startContext.RegisterCompilationEndAction(
                endContext => ReportCalleeSwallows(endContext, swallowVerdicts, deferredLoops));
        });
    }

    // The verdict of a declared body, taken while the compiler hands the body
    // over: the body of every method, lambda and local function of the
    // compilation is judged here, once, and only the verdict is kept. The walk
    // is over the top-level statements of the body - a try that is a statement
    // of the body is the shape - and a top-level try is walked further: over
    // its block, until the first call, and over its catch handlers.
    private static void CollectDeclaredBody(
        OperationAnalysisContext context,
        ConcurrentDictionary<IMethodSymbol, SwallowKind> swallowVerdicts)
    {
        switch (context.Operation)
        {
            case IMethodBodyOperation methodBody:
                {
                    if (context.ContainingSymbol is IMethodSymbol method
                        && ((IOperation?)methodBody.BlockBody ?? methodBody.ExpressionBody) is { } body)
                    {
                        swallowVerdicts[method] = BodySwallows(body);
                    }

                    break;
                }

            case IAnonymousFunctionOperation function:
                {
                    swallowVerdicts[function.Symbol] = BodySwallows(function.Body);
                    break;
                }

            case ILocalFunctionOperation { Body: { } localBody } localFunction:
                {
                    swallowVerdicts[localFunction.Symbol] = BodySwallows(localBody);
                    break;
                }
        }
    }

    private static void AnalyzeLoop(
        OperationAnalysisContext context,
        ConcurrentQueue<(Location Location, string Keyword, IReadOnlyList<(IMethodSymbol Method, bool FalseContinues)> Callees)> deferredLoops)
    {
        ILoopOperation loop = (ILoopOperation)context.Operation;
        HashSet<ISymbol> iterationVariables = CollectIterationVariables(loop);
        HashSet<ISymbol> conditionLocals = CollectConditionLocals(loop);
        HashSet<ISymbol> iterationDependent = CollectIterationDependentSymbols(loop, iterationVariables);

        bool retries = HasRetryingCatch(loop, iterationVariables, conditionLocals, iterationDependent)
            || InvokesDelegateParameter(context.ContainingSymbol, loop, iterationDependent)
            || (conditionLocals.Count is not 0 && ReRunsTestedCall(loop, conditionLocals));
        if (retries)
        {
            context.ReportDiagnostic(Diagnostic.Create(_retryRule, LocationOf(loop), KeywordOf(loop), string.Empty));
            return;
        }

        IReadOnlyList<(IMethodSymbol Method, bool FalseContinues)> callees = CollectSwallowCandidates(loop, iterationDependent, EnclosingBody(loop));
        if (callees.Count is 0)
        {
            return;
        }

        deferredLoops.Enqueue((LocationOf(loop), KeywordOf(loop), callees));
    }

    // The deferred (iv) candidates, judged now that the map of the declared
    // bodies is complete: a loop is reported once, at the first callee whose
    // own body swallows. The loop's tree is not needed here - the location and
    // the keyword were read when the loop was walked.
    private static void ReportCalleeSwallows(
        CompilationAnalysisContext context,
        ConcurrentDictionary<IMethodSymbol, SwallowKind> swallowVerdicts,
        ConcurrentQueue<(Location Location, string Keyword, IReadOnlyList<(IMethodSymbol Method, bool FalseContinues)> Callees)> deferredLoops)
    {
        while (deferredLoops.TryDequeue(out (Location Location, string Keyword, IReadOnlyList<(IMethodSymbol Method, bool FalseContinues)> Callees) deferred))
        {
            foreach ((IMethodSymbol callee, bool falseContinues) in deferred.Callees)
            {
                if (!CalleeVerdict(callee, swallowVerdicts, falseContinues))
                {
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    _retryRule,
                    deferred.Location,
                    deferred.Keyword,
                    CalleeClause(callee)));
                break;
            }
        }
    }

    // The clause the message carries when the swallow sits in a callee: the
    // name of the callee whose own body hides the failure. The inline shape
    // has no callee, and the clause is empty.
    private static string CalleeClause(IMethodSymbol callee) =>
        $" that '{CalleeName(callee)}' swallows";

    // The name the message carries: a method or a local function by its name, a
    // lambda by what it is.
    private static string CalleeName(IMethodSymbol callee) =>
        callee.MethodKind is MethodKind.AnonymousFunction ? "the lambda" : callee.Name;

    private static string KeywordOf(ILoopOperation loop)
    {
        return loop.LoopKind switch
        {
            LoopKind.For => "for",
            LoopKind.ForTo => "for",
            LoopKind.ForEach => "foreach",
            LoopKind.While => loop is IWhileLoopOperation { ConditionIsTop: true } ? "while" : "do",
            _ => "while",
        };
    }

    private static Location LocationOf(ILoopOperation loop)
    {
        return loop.Syntax switch
        {
            WhileStatementSyntax statement => statement.WhileKeyword.GetLocation(),
            DoStatementSyntax statement => statement.DoKeyword.GetLocation(),
            ForStatementSyntax statement => statement.ForKeyword.GetLocation(),
            ForEachStatementSyntax statement => statement.ForEachKeyword.GetLocation(),
            ForEachVariableStatementSyntax statement => statement.ForEachKeyword.GetLocation(),
            _ => loop.Syntax.GetLocation(),
        };
    }

    // (i) The try whose catch swallows the failure and lets the loop run the call again,
    // and independently the exception filter that counts attempts.
    private static bool HasRetryingCatch(
        ILoopOperation loop,
        HashSet<ISymbol> iterationVariables,
        HashSet<ISymbol> conditionLocals,
        HashSet<ISymbol> iterationDependent)
    {
        bool found = false;
        VisitSkippingFunctions(loop.Body, operation =>
        {
            if (found || operation is not ITryOperation tryOperation)
            {
                return;
            }

            bool calls = TryBlockCalls(tryOperation.Body, iterationDependent);
            foreach (ICatchClauseOperation catchClause in tryOperation.Catches)
            {
                if (FilterReadsLoopState(catchClause, iterationVariables, conditionLocals)
                    || (calls && CatchSwallows(catchClause)))
                {
                    found = true;
                }
            }
        }, skipLoops: true);

        return found;
    }

    private static bool TryBlockCalls(IBlockOperation tryBlock, HashSet<ISymbol> iterationDependent)
    {
        foreach (IOperation operation in tryBlock.DescendantsAndSelf())
        {
            if (operation is IInvocationOperation or IObjectCreationOperation
                && FreeOfIterationDependentSymbols(operation, iterationDependent))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FreeOfIterationDependentSymbols(IOperation operation, HashSet<ISymbol> iterationDependent)
    {
        if (iterationDependent.Count is 0)
        {
            return true;
        }

        foreach (IOperation descendant in operation.DescendantsAndSelf())
        {
            if (descendant is ILocalReferenceOperation reference && iterationDependent.Contains(reference.Local))
            {
                return false;
            }
        }

        return true;
    }

    // The iteration variables plus every local declared or assigned inside the loop body,
    // outside lambdas and nested loops, whose value reads an iteration-dependent symbol,
    // computed to a fixpoint: a call that reads any of them works a different item each round.
    private static HashSet<ISymbol> CollectIterationDependentSymbols(ILoopOperation loop, HashSet<ISymbol> iterationVariables)
    {
        HashSet<ISymbol> iterationDependent = new(iterationVariables, SymbolEqualityComparer.Default);
        List<(ILocalSymbol Local, IOperation Value)> writes = CollectLoopBodyLocalWrites(loop);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((ILocalSymbol local, IOperation value) in writes)
            {
                if (!iterationDependent.Contains(local) && ReadsIterationDependentSymbol(value, iterationDependent))
                {
                    _ = iterationDependent.Add(local);
                    changed = true;
                }
            }
        }

        return iterationDependent;
    }

    private static List<(ILocalSymbol Local, IOperation Value)> CollectLoopBodyLocalWrites(ILoopOperation loop)
    {
        List<(ILocalSymbol, IOperation)> writes = [];
        VisitSkippingFunctions(loop.Body, operation =>
        {
            ILocalSymbol? target;
            IOperation? value;
            if (operation is IVariableDeclaratorOperation { Initializer: not null } declarator)
            {
                target = declarator.Symbol;
                value = declarator.Initializer.Value;
            }
            else if (operation is ISimpleAssignmentOperation assignment && SymbolOf(assignment.Target) is ILocalSymbol simpleTarget)
            {
                target = simpleTarget;
                value = assignment.Value;
            }
            else if (operation is ICompoundAssignmentOperation compound && SymbolOf(compound.Target) is ILocalSymbol compoundTarget)
            {
                target = compoundTarget;
                value = compound.Value;
            }
            else
            {
                return;
            }

            writes.Add((target, value));
        }, skipLoops: true);

        return writes;
    }

    private static bool ReadsIterationDependentSymbol(IOperation value, HashSet<ISymbol> iterationDependent)
    {
        foreach (IOperation descendant in value.DescendantsAndSelf())
        {
            if (descendant is ILocalReferenceOperation reference && iterationDependent.Contains(reference.Local))
            {
                return true;
            }
        }

        return false;
    }

    // Neither rethrow (throw; / throw ex), nor leaving the loop through break, return
    // or a throw of a new exception.
    private static bool CatchSwallows(ICatchClauseOperation catchClause)
    {
        bool leavesOrRethrows = false;
        VisitSkippingFunctions(catchClause.Handler, operation =>
        {
            leavesOrRethrows |= operation is IThrowOperation
                or IBranchOperation { BranchKind: BranchKind.Break }
                or IReturnOperation;
        });

        return !leavesOrRethrows;
    }

    private static bool FilterReadsLoopState(
        ICatchClauseOperation catchClause,
        HashSet<ISymbol> iterationVariables,
        HashSet<ISymbol> conditionLocals)
    {
        if (catchClause.Filter is null)
        {
            return false;
        }

        foreach (IOperation operation in catchClause.Filter.DescendantsAndSelf())
        {
            if (operation is ILocalReferenceOperation reference
                && (iterationVariables.Contains(reference.Local) || conditionLocals.Contains(reference.Local)))
            {
                return true;
            }
        }

        return false;
    }

    // (iv) The body calls a method, local function or lambda: the call is deferred
    // and the compilation end decides whether the callee's own body holds the
    // swallow. Nothing is decided here - a callee declared further down the file
    // is as good a candidate as one declared above, and a metadata callee is a
    // miss when the bodies are looked up. The walk does not recurse (a callee that
    // only calls another swallow is not flagged), and a call that reads
    // iteration-dependent symbols stays per-item handling.
    private static List<(IMethodSymbol Method, bool FalseContinues)> CollectSwallowCandidates(
        ILoopOperation loop,
        HashSet<ISymbol> iterationDependent,
        IOperation? enclosingBody)
    {
        List<(IMethodSymbol Method, bool FalseContinues)> callees = [];
        IOperation? condition = loop switch
        {
            IWhileLoopOperation whileLoop => whileLoop.Condition,
            IForLoopOperation forLoop => forLoop.Condition,
            _ => null,
        };
        IOperation[] roots = condition is null ? [loop.Body] : [loop.Body, condition];
        foreach (IOperation root in roots)
        {
            VisitSkippingFunctions(root, operation =>
            {
                if (operation is not IInvocationOperation invocation
                    || !FreeOfIterationDependentSymbols(invocation, iterationDependent))
                {
                    return;
                }

                if (invocation.TargetMethod.ContainingType is INamedTypeSymbol { TypeKind: TypeKind.Delegate })
                {
                    // A delegate runs through its own Invoke, so the callee is the value
                    // behind it: the lambda or the method the delegate holds.
                    if (DelegateCallee(invocation.Instance, enclosingBody) is IMethodSymbol callee)
                    {
                        callees.Add((callee, FalseContinues(invocation)));
                    }

                    return;
                }

                callees.Add((invocation.TargetMethod, FalseContinues(invocation)));
            }, skipLoops: true);
        }

        return callees;
    }

    // Whether the loop goes on when the call returns false: the result is discarded, or
    // it is the condition of the loop itself held by a negation (`while (!Try())`), or
    // it is the condition of an if whose branch for the false does not leave the loop
    // (`if (Try()) break;`, not `if (!Try()) return;`). An await, a ConfigureAwait on
    // the call, parentheses and negations are seen through. A result stored or used
    // some other way is not followed, so it does not count.
    private static bool FalseContinues(IInvocationOperation invocation)
    {
        IOperation current = invocation;
        bool negated = false;
        while (true)
        {
            IOperation? parent = current.Parent;
            if (parent is IUnaryOperation { OperatorKind: UnaryOperatorKind.Not })
            {
                negated = !negated;
            }
            else if (parent is not (IParenthesizedOperation or IAwaitOperation)
                && !(parent is IInvocationOperation { TargetMethod.Name: "ConfigureAwait" } configure
                    && configure.Instance == current))
            {
                break;
            }

            current = parent;
        }

        if (current.Parent is IExpressionStatementOperation)
        {
            return true;
        }

        if (current.Parent is IWhileLoopOperation whileLoop && whileLoop.Condition == current)
        {
            return negated;
        }

        if (current.Parent is IForLoopOperation forLoop && forLoop.Condition == current)
        {
            return negated;
        }

        if (current.Parent is not IConditionalOperation { IsRef: false } conditional
            || conditional.Condition != current)
        {
            return false;
        }

        IOperation? onFalse = negated ? conditional.WhenTrue : conditional.WhenFalse;
        bool leaves = false;
        if (onFalse is not null)
        {
            VisitSkippingFunctions(onFalse, operation =>
            {
                leaves |= operation is IReturnOperation or IThrowOperation
                    or IBranchOperation { BranchKind: BranchKind.Break };
            });
        }

        return !leaves;
    }

    // The callee behind an invoked delegate: the local or the field the delegate
    // sits in gives the value, and the value names the callee.
    private static IMethodSymbol? DelegateCallee(IOperation? instance, IOperation? enclosingBody)
    {
        if (enclosingBody is null)
        {
            return null;
        }

        return SymbolOf(instance) switch
        {
            ILocalSymbol local => DeclaredDelegateCallee(local, enclosingBody),
            IFieldSymbol field => AssignedDelegateCallee(field, enclosingBody),
            _ => null,
        };
    }

    // The delegate a local holds: the value its declaration gives it.
    private static IMethodSymbol? DeclaredDelegateCallee(ISymbol local, IOperation enclosingBody)
    {
        foreach (IOperation operation in enclosingBody.DescendantsAndSelf())
        {
            if (operation is IVariableDeclaratorOperation { Initializer: not null } declarator
                && SymbolEqualityComparer.Default.Equals(declarator.Symbol, local))
            {
                return DelegateValueCallee(declarator.Initializer.Value);
            }
        }

        return null;
    }

    // The delegate a field holds: the value its assignment gives it.
    private static IMethodSymbol? AssignedDelegateCallee(ISymbol field, IOperation enclosingBody)
    {
        foreach (IOperation operation in enclosingBody.DescendantsAndSelf())
        {
            if (operation is ISimpleAssignmentOperation { Target: IFieldReferenceOperation target } assignment
                && SymbolEqualityComparer.Default.Equals(target.Field, field))
            {
                return DelegateValueCallee(assignment.Value);
            }
        }

        return null;
    }

    // The callee a delegate value names: the anonymous function of a lambda, the
    // method of a method group.
    private static IMethodSymbol? DelegateValueCallee(IOperation value)
    {
        return value switch
        {
            IDelegateCreationOperation creation => DelegateValueCallee(creation.Target),
            IAnonymousFunctionOperation function => function.Symbol,
            IMethodReferenceOperation reference => reference.Method,
            IConversionOperation conversion => DelegateValueCallee(conversion.Operand),
            IParenthesizedOperation parenthesized => DelegateValueCallee(parenthesized.Operand),
            _ => null,
        };
    }

    // The verdict of the callee, only when the callee is declared in this
    // compilation: the map holds the verdicts of the bodies the compiler
    // handed here, so a metadata callee is a miss. The map is complete by the
    // compilation end, so the answer does not depend on the order the callee
    // and the loop are declared in. Generic constructs resolve through their
    // original definition, and a partial method through its implementation
    // part.
    private static bool CalleeVerdict(
        IMethodSymbol callee,
        ConcurrentDictionary<IMethodSymbol, SwallowKind> swallowVerdicts,
        bool falseContinues)
    {
        IMethodSymbol original = callee.OriginalDefinition;
        SwallowKind kind = SwallowKind.None;
        if (swallowVerdicts.TryGetValue(original, out SwallowKind own))
        {
            kind = own;
        }
        else if (original.PartialImplementationPart is IMethodSymbol implementation
            && swallowVerdicts.TryGetValue(implementation, out SwallowKind part))
        {
            kind = part;
        }

        return kind.HasFlag(SwallowKind.Failure)
            || (falseContinues && kind.HasFlag(SwallowKind.FalseResult));
    }

    // The same swallow the loop body gets today, applied inside the body of a
    // callee: a try whose block calls something and whose catch neither
    // rethrows nor leaves. The try has to be a statement of the callee's body -
    // the SYNTACTIC position is the rule, not a guess at what the call is for: a
    // try nested in a using, in a branch or in another try is outside the
    // shape, whatever it swallows, and a refactor that changes the nesting
    // changes the answer. The call sites inside the callee are not followed
    // further - the bound is one level - and a nested loop inside it is its own
    // shape.
    //
    // The verdict is a property of the body alone - nothing outside the body is
    // read - so it is taken once, while the body is in hand, and the operation
    // tree is not kept for the compilation end.
    private static SwallowKind BodySwallows(IOperation body)
    {
        SwallowKind kind = SwallowKind.None;
        if (body is not IBlockOperation block)
        {
            return kind;
        }

        foreach (IOperation statement in block.Operations)
        {
            if (statement is not ITryOperation tryOperation
                || !TryBlockCalls(tryOperation.Body, []))
            {
                continue;
            }

            foreach (ICatchClauseOperation catchClause in tryOperation.Catches)
            {
                if (CatchHidesFailure(catchClause))
                {
                    kind |= SwallowKind.Failure;
                }
                else if (CatchReportsFailureAsFalse(catchClause))
                {
                    kind |= SwallowKind.FalseResult;
                }
            }
        }

        return kind;
    }

    // The TryX shape: the callee's catch turns the failure into `return false` - the
    // failure becomes a value the caller's loop can try again on. It is a swallow only
    // where the loop goes on after the false (FalseContinues at the call site): a loop
    // that stops on the false - a server loop, a poll that returns - is not retrying. It is not a swallow when the catch also rethrows or breaks, and not
    // when it takes a cancellation. A catch that returns anything but the constant
    // false (a result, a value the caller must read) is not this shape.
    private static bool CatchReportsFailureAsFalse(ICatchClauseOperation catchClause)
    {
        if (IsCancellation(catchClause.ExceptionType))
        {
            return false;
        }

        bool returnsFalse = false;
        bool rethrowsOrBreaks = false;
        VisitSkippingFunctions(catchClause.Handler, operation =>
        {
            returnsFalse |= operation is IReturnOperation { ReturnedValue.ConstantValue: { HasValue: true, Value: false } };
            rethrowsOrBreaks |= operation is IThrowOperation
                or IBranchOperation { BranchKind: BranchKind.Break };
        });

        return returnsFalse && !rethrowsOrBreaks;
    }

    // The catch hides the failure of the call: it neither rethrows nor leaves, and
    // what it hides is not a cancellation - a swallowed cancellation is a shutdown,
    // not a failure of the action. A clause that takes a cancellation and a failure
    // with it - a catch-all, or a clause beside one for a real failure - still hides
    // a failure.
    private static bool CatchHidesFailure(ICatchClauseOperation catchClause) =>
        CatchSwallows(catchClause) && !IsCancellation(catchClause.ExceptionType);

    // The caught type is a cancellation: OperationCanceledException, the type a
    // shutdown arrives as, or a type derived from it - TaskCanceledException among
    // them. The type the clause binds decides, not the name the clause is written
    // with: the base types are walked, so a derived type is a cancellation, and the
    // binding follows an alias, so an alias is one too. The framework type is the
    // one of the `System` namespace, and that namespace sits in the global
    // namespace - a type of the same name in a namespace of the consumer is not a
    // cancellation.
    private static bool IsCancellation(ITypeSymbol? caught)
    {
        for (INamedTypeSymbol? type = caught as INamedTypeSymbol; type is not null; type = type.BaseType)
        {
            if (type.Name is "OperationCanceledException"
                && type.ContainingNamespace is { Name: "System" } system
                && system.ContainingNamespace is { IsGlobalNamespace: true })
            {
                return true;
            }
        }

        return false;
    }

    // (ii) The condition reads local L, the body assigns L from a call to M, and the
    // same M also assigned L before the loop: the condition-tested call is re-run.
    // A body that reads a condition local consumes the result of that re-run: the loop
    // works on what it read, so it makes progress instead of waiting for the same call
    // to succeed. That is a progress loop, not a retry, and the arm does not report it.
    // Every candidate of the condition is judged: the candidates come in reverse
    // statement order, so a progress local beside a retry flag must not hide the
    // retry. A candidate the body consumes is a progress local, and the next one is
    // judged; a candidate the body does not consume is the retry, and the arm reports
    // it.
    private static bool ReRunsTestedCall(ILoopOperation loop, HashSet<ISymbol> conditionLocals)
    {
        Dictionary<ISymbol, IMethodSymbol> bodyAssignments = CollectCallAssignments(loop.Body, conditionLocals);
        if (bodyAssignments.Count is 0)
        {
            return false;
        }

        IOperation? methodBody = EnclosingBody(loop);
        if (methodBody is null)
        {
            return false;
        }

        Dictionary<ISymbol, IMethodSymbol> beforeAssignments = CollectBeforeCallAssignments(methodBody, loop, conditionLocals);
        foreach (KeyValuePair<ISymbol, IMethodSymbol> bodyAssignment in bodyAssignments)
        {
            if (beforeAssignments.TryGetValue(bodyAssignment.Key, out IMethodSymbol? beforeMethod)
                && SymbolEqualityComparer.Default.Equals(beforeMethod, bodyAssignment.Value)
                && !BodyConsumesResult(loop.Body, bodyAssignment.Key))
            {
                return true;
            }
        }

        return false;
    }

    // The body reads the local the re-run assigns, so the value the re-run produces
    // is consumed: the loop makes progress on what it read. Only the local of the
    // matched re-run counts: a read of another condition local consumes nothing the
    // re-run produces. The re-assignment of the local is the write that produces the
    // new value, not a read of it, so a body that only assigns the local consumes
    // nothing. A read of the OLD value inside the reassignment's own right side
    // (`ok = Check(ok)`) does count: the walk cannot skip a subtree cheaply, and the
    // old value is read either way. A nested loop is walked too: a body that consumes
    // the result through a nested loop (`foreach (var row in batch) rows.Add(row);`)
    // makes progress on what it read, so the paging shape is not a retry. A lambda or
    // a local function stays skipped: a read there runs on its own schedule, not once
    // per iteration, so it is not the body's consumption.
    //
    // Known limit: any read of the waited flag is a consumption, so a retry that reads
    // that flag is no longer reported - a retry that logs the status
    // (`status = Try(); while (status != Ok) { Log(status); status = Try(); }`), a
    // retry that disposes the previous result before the next one
    // (`resp.Dispose(); await Task.Delay(100); resp = await Get();`), and a retry that
    // branches on the status or writes it into an assertion message. SYT0008 is an
    // error, so the noise side is the side we take.
    private static bool BodyConsumesResult(IOperation body, ISymbol consumed)
    {
        List<IOperation> writeTargets = [];
        bool consumedResult = false;
        VisitSkippingFunctions(body, operation =>
        {
            if (consumedResult)
            {
                return;
            }

            if (operation is ISimpleAssignmentOperation assignment
                && assignment.Target is ILocalReferenceOperation target
                && SymbolEqualityComparer.Default.Equals(target.Local, consumed))
            {
                writeTargets.Add(target);
                return;
            }

            if (operation is not ILocalReferenceOperation reference
                || !SymbolEqualityComparer.Default.Equals(reference.Local, consumed)
                || IsWriteTarget(writeTargets, reference))
            {
                return;
            }

            consumedResult = true;
        }, skipLoops: false);

        return consumedResult;
    }

    private static bool IsWriteTarget(List<IOperation> writeTargets, ILocalReferenceOperation reference)
    {
        foreach (IOperation writeTarget in writeTargets)
        {
            if (ReferenceEquals(writeTarget, reference))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<ISymbol, IMethodSymbol> CollectCallAssignments(IOperation root, HashSet<ISymbol> targets)
    {
        Dictionary<ISymbol, IMethodSymbol> assignments = [with(SymbolEqualityComparer.Default)];
        VisitSkippingFunctions(root, operation => RecordCallAssignment(operation, targets, assignments), skipLoops: true);

        return assignments;
    }

    private static void RecordCallAssignment(IOperation operation, HashSet<ISymbol> targets, Dictionary<ISymbol, IMethodSymbol> assignments)
    {
        if (operation is not ISimpleAssignmentOperation assignment
            || SymbolOf(assignment.Target) is not { } target
            || !targets.Contains(target)
            || UnwrapCall(assignment.Value) is not IInvocationOperation invocation)
        {
            return;
        }

        assignments[target] = invocation.TargetMethod;
    }

    // Assignments to a condition local that textually precede the loop: everything in
    // the enclosing body whose syntax starts before the loop's.
    private static Dictionary<ISymbol, IMethodSymbol> CollectBeforeCallAssignments(IOperation methodBody, ILoopOperation loop, HashSet<ISymbol> targets)
    {
        Dictionary<ISymbol, IMethodSymbol> assignments = [with(SymbolEqualityComparer.Default)];
        int loopStart = loop.Syntax.FullSpan.Start;
        foreach (IOperation operation in methodBody.DescendantsAndSelf())
        {
            if (operation.Syntax.FullSpan.Start >= loopStart)
            {
                continue;
            }

            ISymbol? target;
            IOperation? value;
            if (operation is ISimpleAssignmentOperation assignment)
            {
                target = SymbolOf(assignment.Target);
                value = assignment.Value;
            }
            else if (operation is IVariableDeclaratorOperation declarator && declarator.Initializer is not null)
            {
                target = declarator.Symbol;
                value = declarator.Initializer.Value;
            }
            else
            {
                continue;
            }

            if (target is { } assignedLocal
                && targets.Contains(assignedLocal)
                && UnwrapCall(value) is IInvocationOperation invocation)
            {
                assignments[assignedLocal] = invocation.TargetMethod;
            }
        }

        return assignments;
    }

    private static IOperation? EnclosingBody(ILoopOperation loop)
    {
        for (IOperation? current = loop.Parent; current is not null; current = current.Parent)
        {
            IOperation? body = current switch
            {
                IMethodBodyOperation methodBody => (IOperation?)methodBody.BlockBody ?? methodBody.ExpressionBody,
                IConstructorBodyOperation constructorBody => (IOperation?)constructorBody.BlockBody ?? constructorBody.ExpressionBody,
                _ => null,
            };

            if (body is null)
            {
                continue;
            }

            return body;
        }

        return null;
    }

    // (iii) The body invokes a delegate-typed parameter of the containing method,
    // directly or through .Invoke.
    private static bool InvokesDelegateParameter(ISymbol? containingSymbol, ILoopOperation loop, HashSet<ISymbol> iterationDependent)
    {
        if (containingSymbol is not IMethodSymbol containingMethod)
        {
            return false;
        }

        HashSet<ISymbol> delegateParameters = [with(SymbolEqualityComparer.Default)];
        foreach (IParameterSymbol parameter in containingMethod.Parameters)
        {
            if (parameter.Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate })
            {
                _ = delegateParameters.Add(parameter);
            }
        }

        if (delegateParameters.Count is 0)
        {
            return false;
        }

        bool found = false;
        VisitSkippingFunctions(loop.Body, operation => found |= operation is IInvocationOperation invocation
            && invocation.TargetMethod.ContainingType is INamedTypeSymbol { TypeKind: TypeKind.Delegate }
            && SymbolOf(invocation.Instance) is { } receiver
            && delegateParameters.Contains(receiver)
            && FreeOfIterationDependentSymbols(invocation, iterationDependent), skipLoops: true);

        return found;
    }

    private static HashSet<ISymbol> CollectIterationVariables(ILoopOperation loop)
    {
        HashSet<ISymbol> variables = [with(SymbolEqualityComparer.Default)];
        foreach (ILocalSymbol local in loop.Locals)
        {
            _ = variables.Add(local);
        }

        if (loop is IForLoopOperation forLoop)
        {
            foreach (ILocalSymbol local in forLoop.ConditionLocals)
            {
                _ = variables.Add(local);
            }
        }

        return variables;
    }

    private static HashSet<ISymbol> CollectConditionLocals(ILoopOperation loop)
    {
        IOperation? condition = loop switch
        {
            IForLoopOperation forLoop => forLoop.Condition,
            IWhileLoopOperation { ConditionIsTop: true } whileLoop => whileLoop.Condition,
            _ => null,
        };

        HashSet<ISymbol> locals = [with(SymbolEqualityComparer.Default)];
        if (condition is null)
        {
            return locals;
        }

        foreach (IOperation descendant in condition.DescendantsAndSelf())
        {
            if (descendant is ILocalReferenceOperation reference)
            {
                _ = locals.Add(reference.Local);
            }
        }

        return locals;
    }

    // Visits `root` and its descendants, but not inside lambdas or local functions: a
    // statement there runs on the lambda's own schedule, not once per iteration. With
    // skipLoops, a nested loop is skipped too: it is analyzed on its own.
    private static void VisitSkippingFunctions(IOperation root, Action<IOperation> visit, bool skipLoops = false)
    {
        Stack<IOperation> stack = new();
        stack.Push(root);
        while (stack.Count > 0)
        {
            IOperation current = stack.Pop();
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation
                || (skipLoops && current is ILoopOperation))
            {
                continue;
            }

            visit(current);
            foreach (IOperation child in current.ChildOperations)
            {
                stack.Push(child);
            }
        }
    }

    private static ISymbol? SymbolOf(IOperation? value)
    {
        if (value is null)
        {
            return null;
        }

        return Unwrap(value) switch
        {
            ILocalReferenceOperation local => local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            IFieldReferenceOperation field => field.Field,
            _ => null,
        };
    }

    private static IOperation Unwrap(IOperation operation)
    {
        IOperation current = operation;
        while (current is IConversionOperation or IParenthesizedOperation)
        {
            current = current switch
            {
                IConversionOperation converted => converted.Operand,
                IParenthesizedOperation wrapped => wrapped.Operand,
                _ => current,
            };
        }

        return current;
    }

    private static IOperation UnwrapCall(IOperation operation)
    {
        IOperation current = operation;
        while (current is IConversionOperation or IParenthesizedOperation or IAwaitOperation)
        {
            current = current switch
            {
                IConversionOperation converted => converted.Operand,
                IParenthesizedOperation wrapped => wrapped.Operand,
                IAwaitOperation pending => pending.Operation,
                _ => current,
            };
        }

        return current;
    }
}
