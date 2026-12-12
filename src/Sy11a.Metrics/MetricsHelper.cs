// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Sy11a.Metrics;

internal static class MetricsHelper
{
    // The kind of the implicit argument Roslyn 5.12 (SDK 11) adds to the builder call of a
    // collection expression whose target has a `[CollectionBuilder]` (typed as the
    // builder's `ReadOnlySpan<T>` parameter). This project compiles against Roslyn 5.0.0,
    // where the enum member does not exist, so the kind is resolved by name once; under an
    // older host compiler it is null and nothing is skipped (#1330).
    private static readonly OperationKind? _collectionExpressionElementsPlaceholderKind =
        Enum.TryParse("CollectionExpressionElementsPlaceholder", out OperationKind placeholderKind)
            ? placeholderKind
            : null;

    internal static int GetAverageRoundedMetricValue(int total, int childrenCount)
    {
        Debug.Assert(childrenCount is not 0);
        return RoundMetricValue((double)total / childrenCount);
    }

    private static int RoundMetricValue(double value) => (int)Math.Round(value, 0, MidpointRounding.ToEven);

    internal static int NormalizeAndRoundMaintainabilityIndex(double maintIndex)
    {
        maintIndex = Math.Max(0.0, maintIndex);
        return RoundMetricValue(maintIndex / 171.0 * 100.0);
    }

    // The coupled-type set every metric data accumulates into: typed by
    // symbol equality, the one comparer the coupling means.
    internal static ImmutableHashSet<INamedTypeSymbol>.Builder CreateCoupledTypesBuilder()
        => ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    internal static void AddCoupledNamedTypes(ImmutableHashSet<INamedTypeSymbol>.Builder builder, MetricsContext context, ImmutableHashSet<INamedTypeSymbol> coupledTypes)
    {
        foreach (INamedTypeSymbol coupledType in coupledTypes)
        {
            AddCoupledNamedTypesCore(builder, coupledType, context);
        }
    }

    internal static void AddCoupledNamedTypes(ImmutableHashSet<INamedTypeSymbol>.Builder builder, MetricsContext context, ITypeSymbol coupledType)
        => AddCoupledNamedTypesCore(builder, coupledType, context);

    internal static void AddCoupledNamedTypes(ImmutableHashSet<INamedTypeSymbol>.Builder builder, MetricsContext context, ImmutableArray<IParameterSymbol> parameters)
    {
        foreach (IParameterSymbol parameter in parameters)
        {
            AddCoupledNamedTypesCore(builder, parameter.Type, context);
        }
    }

    // The opening measures every member takes, in the order it takes them: the coupled
    // types the member mentions, the lines of code it spans and its complexity. The
    // measures that differ per kind (the coupled types of a field's type, of a method's
    // parameters and return type) follow in the metric data of that kind.
    internal static (
        ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder,
        long linesOfCode,
        int cyclomaticComplexity,
        ComputationalComplexityMetrics computationalComplexityMetrics)
        MeasureMember(ISymbol symbol, MetricsContext context)
    {
        ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder = CreateCoupledTypesBuilder();
        ImmutableArray<SyntaxReference> declarations = symbol.DeclaringSyntaxReferences;
        long linesOfCode = GetLinesOfCode(declarations, symbol, context);
        (int cyclomaticComplexity, ComputationalComplexityMetrics computationalComplexityMetrics) =
            ComputeCoupledTypesAndComplexityExcludingMemberDecls(declarations, symbol, coupledTypesBuilder, context);

        return (coupledTypesBuilder, linesOfCode, cyclomaticComplexity, computationalComplexityMetrics);
    }

    internal static long GetLinesOfCode(ImmutableArray<SyntaxReference> declarations, ISymbol symbol, MetricsContext context)
    {
        long linesOfCode = 0;
        foreach (SyntaxReference decl in declarations)
        {
            SyntaxNode declSyntax = GetTopmostSyntaxNodeForDeclaration(decl, symbol, context);

            // For namespace symbols, don't count lines of code for declarations of child namespaces.
            // For example, "namespace N1.N2 { }" is a declaration reference for N1, but the actual declaration is for N2.
            if (symbol.Kind is SymbolKind.Namespace)
            {
                SemanticModel model = context.GetSemanticModel(declSyntax);
                if (!SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(declSyntax, context.CancellationToken), symbol))
                {
                    continue;
                }
            }

            FileLinePositionSpan linePosition = declSyntax.SyntaxTree.GetLineSpan(declSyntax.FullSpan, context.CancellationToken);
            long delta = linePosition.EndLinePosition.Line - linePosition.StartLinePosition.Line;
            if (delta == 0)
            {
                // Declaration on a single line, we count it as a separate line.
                delta = 1;
            }
            else
            {
                // Ensure that we do not count the leading and trailing empty new lines.
                int additionalNewLines = Math.Max(0, GetNewlineCount(declSyntax.GetLeadingTrivia(), leading: true) + GetNewlineCount(declSyntax.GetTrailingTrivia(), leading: false) - 1);
                delta -= additionalNewLines;
            }

            linesOfCode += delta;
        }

        return linesOfCode;
    }

    private static int GetNewlineCount(SyntaxTriviaList trivialList, bool leading)
    {
        string fullTrivia = trivialList.ToFullString();
        ReadOnlySpan<char> remainingTrivia = fullTrivia.AsSpan();
        return GetNewlineCount(remainingTrivia, leading);
    }

    private static bool TryTakeNextLine(ref ReadOnlySpan<char> remaining, out ReadOnlySpan<char> next, bool leading)
    {
        if (remaining.IsEmpty)
        {
            next = [];
            return false;
        }

        if (leading)
        {
            int index = remaining.IndexOfAny('\r', '\n');
            if (index < 0)
            {
                next = remaining;
                remaining = [];
                return false;
            }

            next = remaining.Slice(0, index);
            if (remaining[index] == '\r' && remaining.Length > index + 1 && remaining[index + 1] == '\n')
            {
                remaining = remaining.Slice(index + 2);
            }
            else
            {
                remaining = remaining.Slice(index + 1);
            }

            return true;
        }

        int lastIndex = remaining.LastIndexOfAny('\r', '\n');
        if (lastIndex < 0)
        {
            next = remaining;
            remaining = [];
            return false;
        }

        next = remaining.Slice(lastIndex + 1);
        if (remaining[lastIndex] == '\n' && lastIndex > 0 && remaining[lastIndex - 1] == '\r')
        {
            remaining = remaining.Slice(0, lastIndex - 1);
        }
        else
        {
            remaining = remaining.Slice(0, lastIndex);
        }

        return true;
    }

    private static int GetNewlineCount(ReadOnlySpan<char> trivia, bool leading)
    {
        int count = 0;
        while (TryTakeNextLine(ref trivia, out ReadOnlySpan<char> next, leading))
        {
            if (!next.IsWhiteSpace())
            {
                break;
            }

            count++;
        }

        return count;
    }

    internal static SyntaxNode GetTopmostSyntaxNodeForDeclaration(SyntaxReference declaration, ISymbol declaredSymbol, MetricsContext context)
    {
        SyntaxNode declSyntax = declaration.GetSyntax(context.CancellationToken);
        if (declSyntax.Language == LanguageNames.VisualBasic)
        {
            SemanticModel model = context.GetSemanticModel(declSyntax);
            while (declSyntax.Parent is not null && SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(declSyntax.Parent, context.CancellationToken), declaredSymbol))
            {
                declSyntax = declSyntax.Parent;
            }
        }

        return declSyntax;
    }

    internal static (int cyclomaticComplexity, ComputationalComplexityMetrics computationalComplexityMetrics) ComputeCoupledTypesAndComplexityExcludingMemberDecls(
        ImmutableArray<SyntaxReference> declarations,
        ISymbol symbol,
        ImmutableHashSet<INamedTypeSymbol>.Builder builder,
        MetricsContext context)
    {
        int cyclomaticComplexity = 0;
        ComputationalComplexityMetrics computationalComplexityMetrics = ComputationalComplexityMetrics.Default;
        HashSet<SyntaxNode> applicableAttributeNodes = [];

        foreach (SyntaxReference declaration in declarations)
        {
            SyntaxNode syntax = GetTopmostSyntaxNodeForDeclaration(declaration, symbol, context);
            Queue<SyntaxNode> nodesToProcess = new();
            nodesToProcess.Enqueue(syntax);

            // Ensure we process parameter initializers and attributes.
            EnqueueParametersAndAttributes(symbol, declaration, nodesToProcess, applicableAttributeNodes, context);

            do
            {
                SyntaxNode node = nodesToProcess.Dequeue();
                ProcessNode(node, syntax, symbol, builder, nodesToProcess, applicableAttributeNodes, context, ref cyclomaticComplexity, ref computationalComplexityMetrics);
            }
            while (nodesToProcess.Count is not 0);
        }

        return (cyclomaticComplexity, computationalComplexityMetrics);
    }

    private static void EnqueueParametersAndAttributes(
        ISymbol symbol,
        SyntaxReference declaration,
        Queue<SyntaxNode> nodesToProcess,
        HashSet<SyntaxNode> applicableAttributeNodes,
        MetricsContext context)
    {
        foreach (IParameterSymbol parameter in GetParameters(symbol))
        {
            SyntaxReference? parameterSyntaxRef = parameter.DeclaringSyntaxReferences.FirstOrDefault();
            if (parameterSyntaxRef is not null)
            {
                SyntaxNode parameterSyntax = parameterSyntaxRef.GetSyntax(context.CancellationToken);
                nodesToProcess.Enqueue(parameterSyntax);
            }
        }

        ImmutableArray<AttributeData> attributes = symbol.GetAttributes();
        if (symbol is IMethodSymbol methodSymbol)
        {
            attributes = attributes.AddRange(methodSymbol.GetReturnTypeAttributes());
        }

        foreach (AttributeData attribute in attributes)
        {
            if (attribute.ApplicationSyntaxReference is not null &&
                attribute.ApplicationSyntaxReference.SyntaxTree == declaration.SyntaxTree)
            {
                SyntaxNode attributeSyntax = attribute.ApplicationSyntaxReference.GetSyntax(context.CancellationToken);
                if (applicableAttributeNodes.Add(attributeSyntax))
                {
                    nodesToProcess.Enqueue(attributeSyntax);
                }
            }
        }
    }

    private static void ProcessNode(
        SyntaxNode node,
        SyntaxNode syntax,
        ISymbol symbol,
        ImmutableHashSet<INamedTypeSymbol>.Builder builder,
        Queue<SyntaxNode> nodesToProcess,
        HashSet<SyntaxNode> applicableAttributeNodes,
        MetricsContext context,
        ref int cyclomaticComplexity,
        ref ComputationalComplexityMetrics computationalComplexityMetrics)
    {
        SemanticModel model = context.GetSemanticModel(node);

        if (!ReferenceEquals(node, syntax))
        {
            ISymbol? declaredSymbol = model.GetDeclaredSymbol(node, context.CancellationToken);
            if (declaredSymbol is not null && !SymbolEqualityComparer.Default.Equals(symbol, declaredSymbol) && declaredSymbol.Kind is not SymbolKind.Parameter)
            {
                // Skip member declarations.
                return;
            }
        }

        TypeInfo typeInfo = model.GetTypeInfo(node, context.CancellationToken);
        AddCoupledNamedTypesCore(builder, typeInfo.Type, context);

        IOperation? operationBlock = model.GetOperation(node, context.CancellationToken);
        if (operationBlock is not null && operationBlock.Parent is null)
        {
            ProcessOperationBlock(node, operationBlock, builder, applicableAttributeNodes, context, ref cyclomaticComplexity, ref computationalComplexityMetrics);
        }
        else
        {
            // Enqueue child nodes for further processing.
            foreach (SyntaxNode child in node.ChildNodes())
            {
                nodesToProcess.Enqueue(child);
            }
        }
    }

    private static void ProcessOperationBlock(
        SyntaxNode node,
        IOperation operationBlock,
        ImmutableHashSet<INamedTypeSymbol>.Builder builder,
        HashSet<SyntaxNode> applicableAttributeNodes,
        MetricsContext context,
        ref int cyclomaticComplexity,
        ref ComputationalComplexityMetrics computationalComplexityMetrics)
    {
        switch (operationBlock.Kind)
        {
            case OperationKind.Block:
            case OperationKind.MethodBodyOperation:
            case OperationKind.ConstructorBodyOperation:
                {
                    cyclomaticComplexity++;
                    break;
                }

            case OperationKind.Attribute:
            case OperationKind.None:
                {
                    // Skip non-applicable attributes.
                    if (!applicableAttributeNodes.Contains(node))
                    {
                        return;
                    }

                    break;
                }
        }

        computationalComplexityMetrics = computationalComplexityMetrics.Union(ComputationalComplexityMetrics.Compute(operationBlock));

        // Add used types within executable code in the operation tree.
        foreach (IOperation operation in operationBlock.DescendantsAndSelf())
        {
            if (!operation.IsImplicit && HasConditionalLogic(operation))
            {
                cyclomaticComplexity++;
            }

            // The type of the collection-expression elements placeholder is not counted: it is
            // compiler-synthesized, the source never names it, and the SYA0103 thresholds were
            // calibrated without it. A deliberate departure from the SDK 11 CA1506 value
            // (#1330); the children and the member / invocation additions below still apply.
            if (operation.Kind != _collectionExpressionElementsPlaceholderKind)
            {
                AddCoupledNamedTypesCore(builder, operation.Type, context);
            }

            // Handle static member accesses specially as there is no operation for static type off which the member is accessed.
            if (operation is IMemberReferenceOperation memberReference &&
                memberReference.Member.IsStatic)
            {
                AddCoupledNamedTypesCore(builder, memberReference.Member.ContainingType, context);
            }
            else if (operation is IInvocationOperation invocation &&
                (invocation.TargetMethod.IsStatic || invocation.TargetMethod.IsExtensionMethod))
            {
                AddCoupledNamedTypesCore(builder, invocation.TargetMethod.ContainingType, context);
            }
        }
    }

    private static bool HasConditionalLogic(IOperation operation)
    {
        switch (operation.Kind)
        {
            case OperationKind.CaseClause:
            case OperationKind.Coalesce:
            case OperationKind.Conditional:
            case OperationKind.ConditionalAccess:
            case OperationKind.Loop:
                return true;

            case OperationKind.BinaryOperator:
                {
                    IBinaryOperation binaryOperation = (IBinaryOperation)operation;
                    return binaryOperation.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr
                        || (binaryOperation.Type?.SpecialType is SpecialType.System_Boolean
                            && binaryOperation.OperatorKind is BinaryOperatorKind.Or or BinaryOperatorKind.And);
                }

            default:
                return false;
        }
    }

    private static void AddCoupledNamedTypesCore(ImmutableHashSet<INamedTypeSymbol>.Builder builder, ITypeSymbol? typeOpt, MetricsContext context)
    {
        if (typeOpt is not INamedTypeSymbol usedType || IsIgnoreableType(usedType, context))
        {
            return;
        }

        // Save the OriginalDefinition of the type as IEnumerable<int> and IEnumerable<float>
        // should register only one IEnumerable...
        _ = builder.Add(usedType.OriginalDefinition);

        // ... but always parse the generic type arguments as IEnumerable<int> and IEnumerable<float>
        // should register int and float.
        if (!usedType.IsGenericType)
        {
            return;
        }

        AddCoupledNamedTypesCore(builder, usedType.TypeArguments, context);
    }

    private static void AddCoupledNamedTypesCore(ImmutableHashSet<INamedTypeSymbol>.Builder builder, ImmutableArray<ITypeSymbol> typeArguments, MetricsContext context)
    {
        foreach (ITypeSymbol type in typeArguments)
        {
            AddCoupledNamedTypesCore(builder, type, context);
        }
    }

    private static bool IsIgnoreableType(INamedTypeSymbol namedType, MetricsContext context)
    {
        return namedType.SpecialType switch
        {
            SpecialType.System_Boolean
            or SpecialType.System_Byte
            or SpecialType.System_Char
            or SpecialType.System_Double
            or SpecialType.System_Int16
            or SpecialType.System_Int32
            or SpecialType.System_Int64
            or SpecialType.System_UInt16
            or SpecialType.System_UInt32
            or SpecialType.System_UInt64
            or SpecialType.System_IntPtr
            or SpecialType.System_UIntPtr
            or SpecialType.System_SByte
            or SpecialType.System_Single
            or SpecialType.System_String
            or SpecialType.System_Object
            or SpecialType.System_ValueType
            or SpecialType.System_Void => true,
            _ => namedType.IsAnonymousType
                || HasGeneratedCodeAttribute(namedType, context),
        };
    }

    private static bool HasGeneratedCodeAttribute(INamedTypeSymbol namedType, MetricsContext context)
    {
        foreach (AttributeData attribute in namedType.GetAttributes())
        {
            if (attribute.AttributeClass is not null &&
                (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, context.CompilerGeneratedAttribute) ||
                 SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, context.GeneratedCodeAttribute)))
            {
                return true;
            }
        }

        return false;
    }

    internal static void RemoveContainingTypes(ISymbol symbol, ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder)
    {
        INamedTypeSymbol? namedType = symbol as INamedTypeSymbol ?? symbol.ContainingType;
        while (namedType is not null)
        {
            _ = coupledTypesBuilder.Remove(namedType);
            namedType = namedType.ContainingType;
        }
    }

    internal static ImmutableArray<IParameterSymbol> GetParameters(ISymbol member)
    {
        return member.Kind switch
        {
            SymbolKind.Method => ((IMethodSymbol)member).Parameters,
            SymbolKind.Property => ((IPropertySymbol)member).Parameters,
            _ => [],
        };
    }
}
