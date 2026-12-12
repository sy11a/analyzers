using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Sy11a.Analyzers.Suppressors;

/// <summary>
/// The SYS0003 refusal walk: a body refuses the suppression on a sign-out
/// call (SignOut on ControllerBase or Results.SignOut, SignOutAsync on the
/// authentication extensions, on IAuthenticationService or on SignInManager),
/// on a SignOutResult creation, or on an invocation returning a SignOutResult,
/// a derived type or a SignOutHttpResult, directly or as the Task or
/// ValueTask result. Every statically bound invocation, object creation and
/// property accessor (an expression-bodied getter included), every method
/// group used as a value, every user-defined operator use and every
/// user-defined conversion, cast or implicit, with a source body in the
/// same compilation is followed recursively, with a cycle guard on the
/// method symbols and a depth limit of eight; a deeper chain refuses,
/// fail closed. Documented limits: virtual, abstract, override and
/// interface dispatch, delegate invocation and dynamic are not followed,
/// nor are calls the compiler inserts (Dispose in using,
/// GetEnumerator/MoveNext in foreach, GetAwaiter, Deconstruct,
/// collection-initializer Add, event accessors, compound-assignment and
/// true/false operators), and a Results&lt;...&gt; union return type is not
/// refused. The depth counts along the first path the walk finds, and
/// errs toward refusing.
/// </summary>
internal static class SignOutRefusal
{
    private const int MaxDepth = 8;

    // The endpoint's own body is walked at depth 0 and every followed call
    // adds one; a body deeper than MaxDepth refuses (fail closed).
    internal static bool Refuses(
        MethodDeclarationSyntax declaration,
        SemanticModel model,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        CancellationToken cancellationToken)
    {
        HashSet<IMethodSymbol> visited = [with(SymbolEqualityComparer.Default)];
        return BodyRefuses(declaration.Body, model, types, getSemanticModel, visited, 0, cancellationToken)
            || BodyRefuses(declaration.ExpressionBody, model, types, getSemanticModel, visited, 0, cancellationToken);
    }

    private static bool BodyRefuses(
        SyntaxNode? body,
        SemanticModel model,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            return false;
        }

        if (depth > MaxDepth)
        {
            return true;
        }

        foreach (SyntaxNode node in body.DescendantNodes())
        {
            if (NodeRefuses(node, model, types, getSemanticModel, visited, depth, cancellationToken))
            {
                return true;
            }
        }
        return false;
    }

    private static bool NodeRefuses(
        SyntaxNode node,
        SemanticModel model,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (node is InvocationExpressionSyntax invocation)
        {
            return RefusesAtInvocation(invocation, model, types, getSemanticModel, visited, depth, cancellationToken);
        }

        if (node is BaseObjectCreationExpressionSyntax creation)
        {
            return RefusesAtCreation(creation, model, types, getSemanticModel, visited, depth, cancellationToken);
        }

        if (node is BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax
            && model.GetSymbolInfo(node, cancellationToken).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } operatorMethod
            && RefusesThrough(operatorMethod, types, getSemanticModel, visited, depth, cancellationToken))
        {
            return true;
        }

        // An explicit cast binds to the user-defined operator through its
        // symbol, not through GetConversion.
        if (node is CastExpressionSyntax cast
            && model.GetSymbolInfo(cast, cancellationToken).Symbol is IMethodSymbol { MethodKind: MethodKind.Conversion } castMethod
            && RefusesThrough(castMethod, types, getSemanticModel, visited, depth, cancellationToken))
        {
            return true;
        }

        if (node is ExpressionSyntax expression)
        {
            Conversion conversion = model.GetConversion(expression, cancellationToken);
            if (RefusesAtMethodGroup(expression, conversion, model, types, getSemanticModel, visited, depth, cancellationToken))
            {
                return true;
            }

            if (conversion.MethodSymbol is IMethodSymbol { MethodKind: MethodKind.Conversion } conversionMethod
                && RefusesThrough(conversionMethod, types, getSemanticModel, visited, depth, cancellationToken))
            {
                return true;
            }
        }

        return node is IdentifierNameSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax
            && RefusesAtProperty(node, model, types, getSemanticModel, visited, depth, cancellationToken);
    }

    private static bool RefusesAtInvocation(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
        {
            return false;
        }

        return MethodRefuses(method, types, getSemanticModel, visited, depth, cancellationToken);
    }

    // A method group used as a value (Func<Task> f = LeaveAsync;,
    // Task.Run(LeaveAsync)) refuses when its method does. The name
    // inside an invoked member access is also checked, harmlessly:
    // same symbol, the visited set stops a second walk. A method name
    // inside nameof needs no guard (#895): it has no method-group
    // conversion and binds to no symbol, only to candidates.
    private static bool RefusesAtMethodGroup(
        ExpressionSyntax expression,
        Conversion conversion,
        SemanticModel model,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (conversion.IsMethodGroup && conversion.MethodSymbol is IMethodSymbol groupMethod)
        {
            return MethodRefuses(groupMethod, types, getSemanticModel, visited, depth, cancellationToken);
        }

        if (expression.Parent is InvocationExpressionSyntax invocation && invocation.Expression == expression)
        {
            return false;
        }

        return model.GetSymbolInfo(expression, cancellationToken).Symbol is IMethodSymbol method
            && MethodRefuses(method, types, getSemanticModel, visited, depth, cancellationToken);
    }

    // nameof(Property) names the property without running an accessor
    // (#895). Only the compiler's own nameof counts, decided by its
    // operation: a call to a user symbol named nameof, bound or late-bound
    // (dynamic, no symbol either), evaluates its arguments.
    private static bool IsNameOfArgument(
        SyntaxNode expression,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        for (SyntaxNode? parent = expression.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } invocation
                && model.GetOperation(invocation, cancellationToken) is INameOfOperation)
            {
                return true;
            }
        }

        return false;
    }

    private static bool MethodRefuses(
        IMethodSymbol method,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        IMethodSymbol target = method.ReducedFrom ?? method;
        return IsRefusingCall(target, types)
            || RefusesThrough(target, types, getSemanticModel, visited, depth, cancellationToken);
    }

    private static bool RefusesAtCreation(
        BaseObjectCreationExpressionSyntax creation,
        SemanticModel model,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        IMethodSymbol? constructor = model.GetSymbolInfo(creation, cancellationToken).Symbol as IMethodSymbol;
        ITypeSymbol? created = model.GetTypeInfo(creation, cancellationToken).Type ?? constructor?.ContainingType;

        return IsSignOutResultOrDerived(created, types.SignOutResult)
            || (constructor is not null
                && RefusesThrough(constructor, types, getSemanticModel, visited, depth, cancellationToken));
    }

    // A property or indexer access follows the accessor that runs: the
    // getter for a read, the setter for a write, and both for a compound
    // assignment, which reads and writes. A property named inside nameof
    // runs no accessor.
    private static bool RefusesAtProperty(
        SyntaxNode node,
        SemanticModel model,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (model.GetSymbolInfo(node, cancellationToken).Symbol is not IPropertySymbol property
            || IsNameOfArgument(node, model, cancellationToken))
        {
            return false;
        }

        if (node.Parent is AssignmentExpressionSyntax assignment && assignment.Left == node)
        {
            return RefusesThrough(property.SetMethod, types, getSemanticModel, visited, depth, cancellationToken)
                || (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    && RefusesThrough(property.GetMethod, types, getSemanticModel, visited, depth, cancellationToken));
        }

        return RefusesThrough(property.GetMethod, types, getSemanticModel, visited, depth, cancellationToken);
    }

    // Follows one statically bound call into the source bodies it declares
    // in this compilation; a method already visited is walked once.
    private static bool RefusesThrough(
        IMethodSymbol? method,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (method is null)
        {
            return false;
        }

        // A partial method call binds to its definition, which has no
        // body: the implementation part, when present, is the body to walk.
        IMethodSymbol target = method.PartialImplementationPart ?? method;
        if (IsDispatch(target) || !visited.Add(target.OriginalDefinition))
        {
            return false;
        }

        // A constructor also runs its type's non-static field and
        // property initializers, covered even when it is implicit, and
        // one without a written initializer chains to the base type's
        // parameterless constructor.
        if (target.MethodKind is MethodKind.Constructor
            && (TypeInitializersRefuse(
                    target.ContainingType,
                    types,
                    getSemanticModel,
                    visited,
                    depth + 1,
                    cancellationToken)
                || ImplicitBaseConstructorRefuses(
                    target,
                    types,
                    getSemanticModel,
                    visited,
                    depth,
                    cancellationToken)))
        {
            return true;
        }

        foreach (SyntaxReference reference in target.DeclaringSyntaxReferences)
        {
            if (DeclarationRefuses(
                    reference.GetSyntax(cancellationToken),
                    target,
                    types,
                    getSemanticModel,
                    visited,
                    depth + 1,
                    cancellationToken))
            {
                return true;
            }
        }
        return false;
    }

    // Walks one declaration of a followed method: its body, and for a
    // constructor also its : this(...)/: base(...) initializer; a
    // primary constructor's declaration is its type, whose base-type
    // argument list is walked instead (only for a constructor: a
    // record's synthesized members share the type as their declaring
    // syntax and have no such list of their own).
    private static bool DeclarationRefuses(
        SyntaxNode declaration,
        IMethodSymbol method,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (declaration is ConstructorDeclarationSyntax constructor
            && ConstructorInitializerRefuses(constructor, types, getSemanticModel, visited, depth, cancellationToken))
        {
            return true;
        }

        if (method.MethodKind is MethodKind.Constructor
            && declaration is TypeDeclarationSyntax { ParameterList: not null } primary
            && PrimaryConstructorBaseRefuses(primary, types, getSemanticModel, visited, depth, cancellationToken))
        {
            return true;
        }

        return GetBody(declaration) is { } body
            && BodyRefuses(
                body,
                getSemanticModel(body.SyntaxTree),
                types,
                getSemanticModel,
                visited,
                depth,
                cancellationToken);
    }

    // The constructor initializer's argument list runs before the body
    // and is walked at its depth; the constructor it binds to is
    // followed under the same rules.
    private static bool ConstructorInitializerRefuses(
        ConstructorDeclarationSyntax constructor,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (constructor.Initializer is not { } initializer)
        {
            return false;
        }

        SemanticModel model = getSemanticModel(initializer.SyntaxTree);
        return BodyRefuses(initializer, model, types, getSemanticModel, visited, depth, cancellationToken)
            || (model.GetSymbolInfo(initializer, cancellationToken).Symbol is IMethodSymbol chained
                && RefusesThrough(chained, types, getSemanticModel, visited, depth, cancellationToken));
    }

    // A constructor without a written initializer (an implicit one has
    // no declaration) still calls a base constructor its implicit
    // base() binds to: one whose parameters are all optional or params
    // (a parameterless one included); the base's own field initializers
    // come with it through the constructor handling in RefusesThrough.
    private static bool ImplicitBaseConstructorRefuses(
        IMethodSymbol constructor,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (HasWrittenInitializer(constructor, cancellationToken)
            || constructor.ContainingType?.BaseType is not { } baseType)
        {
            return false;
        }

        foreach (IMethodSymbol candidate in baseType.InstanceConstructors)
        {
            if (AllParametersOptionalOrParams(candidate)
                && RefusesThrough(candidate, types, getSemanticModel, visited, depth + 1, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    // The implicit base() passes no arguments, so it binds to a base
    // constructor whose every parameter is optional or params; a
    // constructor without parameters qualifies.
    private static bool AllParametersOptionalOrParams(IMethodSymbol constructor)
    {
        foreach (IParameterSymbol parameter in constructor.Parameters)
        {
            if (!parameter.IsOptional && !parameter.IsParams)
            {
                return false;
            }
        }

        return true;
    }

    // A written initializer is a : this(...)/: base(...) clause; a
    // primary constructor's initializer is its base-type argument list,
    // which class X(int a) : Base does not write.
    private static bool HasWrittenInitializer(IMethodSymbol constructor, CancellationToken cancellationToken)
    {
        foreach (SyntaxReference reference in constructor.DeclaringSyntaxReferences)
        {
            SyntaxNode declaration = reference.GetSyntax(cancellationToken);
            if (declaration is ConstructorDeclarationSyntax { Initializer: not null })
            {
                return true;
            }

            if (declaration is TypeDeclarationSyntax { ParameterList: not null } primary
                && primary.BaseList is { } baseList
                && HasPrimaryConstructorBase(baseList))
            {
                return true;
            }
        }

        return false;
    }

    // A base type carrying an argument list; its presence alone makes
    // the primary constructor's initializer written.
    private static bool HasPrimaryConstructorBase(BaseListSyntax baseList)
    {
        foreach (BaseTypeSyntax baseType in baseList.Types)
        {
            if (baseType is PrimaryConstructorBaseTypeSyntax)
            {
                return true;
            }
        }

        return false;
    }

    // A primary constructor's : Base(...) is its initializer: the
    // argument list runs before the base constructor, and the
    // constructor it binds to is followed under the same rules.
    private static bool PrimaryConstructorBaseRefuses(
        TypeDeclarationSyntax type,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (type.BaseList is null)
        {
            return false;
        }

        foreach (BaseTypeSyntax baseType in type.BaseList.Types)
        {
            if (baseType is not PrimaryConstructorBaseTypeSyntax primaryBase)
            {
                continue;
            }

            SemanticModel model = getSemanticModel(primaryBase.SyntaxTree);
            if (BodyRefuses(primaryBase.ArgumentList, model, types, getSemanticModel, visited, depth, cancellationToken)
                || (model.GetSymbolInfo(primaryBase, cancellationToken).Symbol is IMethodSymbol chained
                    && RefusesThrough(chained, types, getSemanticModel, visited, depth, cancellationToken)))
            {
                return true;
            }
        }

        return false;
    }

    // The non-static field and property initializers of the constructed
    // type's source declarations run with the constructor and are walked
    // at its depth; a type whose constructor is implicit is covered.
    private static bool TypeInitializersRefuse(
        INamedTypeSymbol? type,
        Types types,
        Func<SyntaxTree, SemanticModel> getSemanticModel,
        HashSet<IMethodSymbol> visited,
        int depth,
        CancellationToken cancellationToken)
    {
        if (type is null)
        {
            return false;
        }

        foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(cancellationToken) is not TypeDeclarationSyntax declaration)
            {
                continue;
            }

            foreach (MemberDeclarationSyntax member in declaration.Members)
            {
                foreach (EqualsValueClauseSyntax initializer in InitializersOf(member))
                {
                    if (BodyRefuses(
                            initializer,
                            getSemanticModel(initializer.SyntaxTree),
                            types,
                            getSemanticModel,
                            visited,
                            depth,
                            cancellationToken))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    // The initializer clauses of a member: every variable of a
    // non-static field and the initializer of a non-static property.
    private static IEnumerable<EqualsValueClauseSyntax> InitializersOf(MemberDeclarationSyntax member)
    {
        switch (member)
        {
            case FieldDeclarationSyntax field when !field.Modifiers.Any(SyntaxKind.StaticKeyword):
                {
                    foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
                    {
                        if (variable.Initializer is { } initializer)
                        {
                            yield return initializer;
                        }
                    }

                    break;
                }
            case PropertyDeclarationSyntax property
                when property.Initializer is { } initializer && !property.Modifiers.Any(SyntaxKind.StaticKeyword):
                {
                    yield return initializer;
                    break;
                }
        }
    }

    // Virtual, abstract and override methods may reach another
    // implementation at run time, and so may an interface member that is
    // not static and not private (a static or private one is statically
    // bound and followed): they are never followed (documented limit, no
    // refusal for them).
    private static bool IsDispatch(IMethodSymbol method)
    {
        return method.IsVirtual || method.IsAbstract || method.IsOverride
            || (method.ContainingType?.TypeKind is TypeKind.Interface
                && !method.IsStatic
                && method.DeclaredAccessibility is not Accessibility.Private);
    }

    private static SyntaxNode? GetBody(SyntaxNode declaration)
    {
        return declaration switch
        {
            MethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody,
            LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody,
            ConstructorDeclarationSyntax constructor => (SyntaxNode?)constructor.Body ?? constructor.ExpressionBody,
            AccessorDeclarationSyntax accessor => (SyntaxNode?)accessor.Body ?? accessor.ExpressionBody,
            OperatorDeclarationSyntax @operator => (SyntaxNode?)@operator.Body ?? @operator.ExpressionBody,
            ConversionOperatorDeclarationSyntax conversion => (SyntaxNode?)conversion.Body ?? conversion.ExpressionBody,
            ArrowExpressionClauseSyntax arrow => arrow,
            _ => null,
        };
    }

    private static bool IsRefusingCall(IMethodSymbol method, Types types)
    {
        return IsControllerBaseSignOut(method, types.ControllerBase)
            || IsSignOutAsyncCall(method, types.Extensions)
            || IsResultsSignOut(method, types.Results)
            || IsSignOutAsyncOnAuthenticationService(method, types.AuthenticationService)
            || IsSignOutAsyncOnSignInManager(method, types.SignInManager)
            || ReturnsSignOutResult(method, types);
    }

    private static bool IsControllerBaseSignOut(IMethodSymbol method, INamedTypeSymbol? controllerBase)
    {
        if (method.Name is not "SignOut")
        {
            return false;
        }

        for (IMethodSymbol? current = method.OriginalDefinition; current is not null; current = current.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(current.ContainingType, controllerBase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsSignOutAsyncCall(IMethodSymbol method, INamedTypeSymbol? extensions)
    {
        return method.Name is "SignOutAsync"
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, extensions);
    }

    // Results.SignOut returns IResult, so the return-type check misses it.
    private static bool IsResultsSignOut(IMethodSymbol method, INamedTypeSymbol? results)
    {
        return results is not null
            && method.Name is "SignOut"
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, results);
    }

    // SignOutAsync on IAuthenticationService also refuses when the called
    // method implements the interface member, implicitly or explicitly.
    private static bool IsSignOutAsyncOnAuthenticationService(IMethodSymbol method, INamedTypeSymbol? authenticationService)
    {
        if (authenticationService is null || method.Name is not "SignOutAsync")
        {
            return false;
        }

        if (SymbolEqualityComparer.Default.Equals(method.ContainingType, authenticationService))
        {
            return true;
        }

        foreach (ISymbol member in authenticationService.GetMembers())
        {
            if (member is IMethodSymbol { Name: "SignOutAsync" } interfaceMethod
                && ImplementsInterfaceMember(method, interfaceMethod))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ImplementsInterfaceMember(IMethodSymbol method, IMethodSymbol interfaceMethod)
    {
        IMethodSymbol? implementation = method.ContainingType?.FindImplementationForInterfaceMember(interfaceMethod) as IMethodSymbol;
        for (IMethodSymbol? current = method; current is not null; current = current.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(implementation, current)
                || ImplementsExplicitly(current, interfaceMethod))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ImplementsExplicitly(IMethodSymbol method, IMethodSymbol interfaceMethod)
    {
        foreach (IMethodSymbol explicitImplementation in method.ExplicitInterfaceImplementations)
        {
            if (SymbolEqualityComparer.Default.Equals(explicitImplementation, interfaceMethod))
            {
                return true;
            }
        }
        return false;
    }

    // SignOutAsync on SignInManager<TUser> counts on the constructed
    // manager and on overrides; the manager is compared by its
    // OriginalDefinition, like IsControllerBaseSignOut.
    private static bool IsSignOutAsyncOnSignInManager(IMethodSymbol method, INamedTypeSymbol? signInManager)
    {
        if (signInManager is null || method.Name is not "SignOutAsync")
        {
            return false;
        }

        for (IMethodSymbol? current = method.OriginalDefinition; current is not null; current = current.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(current.ContainingType?.OriginalDefinition, signInManager))
            {
                return true;
            }
        }
        return false;
    }

    // A return type that is, or derives from, SignOutResult, or is
    // SignOutHttpResult, directly or as the single type argument of
    // Task<T> or ValueTask<T>, refuses the suppression.
    private static bool ReturnsSignOutResult(IMethodSymbol method, Types types)
    {
        ITypeSymbol returnType = UnwrapTaskResult(method.ReturnType, types);

        return IsSignOutResultOrDerived(returnType, types.SignOutResult)
            || IsSignOutHttpResult(returnType, types.SignOutHttpResult);
    }

    private static ITypeSymbol UnwrapTaskResult(ITypeSymbol type, Types types)
    {
        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } constructed
            && (SymbolEqualityComparer.Default.Equals(constructed.OriginalDefinition, types.TaskOfT)
                || SymbolEqualityComparer.Default.Equals(constructed.OriginalDefinition, types.ValueTaskOfT)))
        {
            return constructed.TypeArguments[0];
        }

        return type;
    }

    private static bool IsSignOutHttpResult(ITypeSymbol type, INamedTypeSymbol? signOutHttpResult)
    {
        return signOutHttpResult is not null
            && SymbolEqualityComparer.Default.Equals(type, signOutHttpResult);
    }

    private static bool IsSignOutResultOrDerived(ITypeSymbol? type, INamedTypeSymbol? signOutResult)
    {
        if (signOutResult is null)
        {
            return false;
        }

        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, signOutResult))
            {
                return true;
            }
        }
        return false;
    }

    // SignOutResult is required for the suppression (checked in
    // OpenIddictTypes.Usable); every other type is optional, and a null
    // one turns off only its own refusal check.
    internal readonly struct Types
    {
        internal Types(
            INamedTypeSymbol? controllerBase,
            INamedTypeSymbol? extensions,
            INamedTypeSymbol? signOutResult,
            INamedTypeSymbol? signOutHttpResult,
            INamedTypeSymbol? results,
            INamedTypeSymbol? authenticationService,
            INamedTypeSymbol? signInManager,
            INamedTypeSymbol? taskOfT,
            INamedTypeSymbol? valueTaskOfT)
        {
            ControllerBase = controllerBase;
            Extensions = extensions;
            SignOutResult = signOutResult;
            SignOutHttpResult = signOutHttpResult;
            Results = results;
            AuthenticationService = authenticationService;
            SignInManager = signInManager;
            TaskOfT = taskOfT;
            ValueTaskOfT = valueTaskOfT;
        }

        internal INamedTypeSymbol? ControllerBase { get; }

        internal INamedTypeSymbol? Extensions { get; }

        internal INamedTypeSymbol? SignOutResult { get; }

        internal INamedTypeSymbol? SignOutHttpResult { get; }

        internal INamedTypeSymbol? Results { get; }

        internal INamedTypeSymbol? AuthenticationService { get; }

        internal INamedTypeSymbol? SignInManager { get; }

        internal INamedTypeSymbol? TaskOfT { get; }

        internal INamedTypeSymbol? ValueTaskOfT { get; }
    }
}
