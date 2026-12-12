// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Sy11a.Metrics;

/// <summary>
/// Calculates computational complexity metrics based on the number
/// of operators and operands found in the code.
/// </summary>
/// <remarks>This metric is based off of the Halstead metric.</remarks>
internal sealed class ComputationalComplexityMetrics
{
    private static readonly object _nullConstantPlaceholder = new();

    internal static readonly ComputationalComplexityMetrics Default = new(0, 0, 0, 0, 0, [],
        [], [], [], [], []);

    private readonly long _symbolUsageCounts;
    private readonly long _constantUsageCounts;
    private readonly ImmutableHashSet<OperationKind> _distinctOperatorKinds;
    private readonly ImmutableHashSet<BinaryOperatorKind> _distinctBinaryOperatorKinds;
    private readonly ImmutableHashSet<UnaryOperatorKind> _distinctUnaryOperatorKinds;
    private readonly ImmutableHashSet<CaseKind> _distinctCaseKinds;
    private readonly ImmutableHashSet<ISymbol> _distinctReferencedSymbols;
    private readonly ImmutableHashSet<object> _distinctReferencedConstants;

    private ComputationalComplexityMetrics(
        long executableLinesOfCode,
        long effectiveLinesOfMaintainableCode,
        long operatorUsageCounts,
        long symbolUsageCounts,
        long constantUsageCounts,
        ImmutableHashSet<OperationKind> distinctOperatorKinds,
        ImmutableHashSet<BinaryOperatorKind> distinctBinaryOperatorKinds,
        ImmutableHashSet<UnaryOperatorKind> distinctUnaryOperatorKinds,
        ImmutableHashSet<CaseKind> distinctCaseKinds,
        ImmutableHashSet<ISymbol> distinctReferencedSymbols,
        ImmutableHashSet<object> distinctReferencedConstants)
    {
        ExecutableLines = executableLinesOfCode;
        EffectiveLinesOfCode = effectiveLinesOfMaintainableCode;
        TotalOperators = operatorUsageCounts;
        _symbolUsageCounts = symbolUsageCounts;
        _constantUsageCounts = constantUsageCounts;
        _distinctOperatorKinds = distinctOperatorKinds;
        _distinctBinaryOperatorKinds = distinctBinaryOperatorKinds;
        _distinctUnaryOperatorKinds = distinctUnaryOperatorKinds;
        _distinctCaseKinds = distinctCaseKinds;
        _distinctReferencedSymbols = distinctReferencedSymbols;
        _distinctReferencedConstants = distinctReferencedConstants;
    }

    private static ComputationalComplexityMetrics Create(
        long executableLinesOfCode,
        long operatorUsageCounts,
        long symbolUsageCounts,
        long constantUsageCounts,
        bool hasSymbolInitializer,
        ImmutableHashSet<OperationKind> distinctOperatorKinds,
        ImmutableHashSet<BinaryOperatorKind> distinctBinaryOperatorKinds,
        ImmutableHashSet<UnaryOperatorKind> distinctUnaryOperatorKinds,
        ImmutableHashSet<CaseKind> distinctCaseKinds,
        ImmutableHashSet<ISymbol> distinctReferencedSymbols,
        ImmutableHashSet<object> distinctReferencedConstants)
    {
        if (executableLinesOfCode == 0 && operatorUsageCounts == 0 && symbolUsageCounts == 0 && constantUsageCounts == 0 && !hasSymbolInitializer)
        {
            return Default;
        }

        // Use incremented count for maintainable code lines for symbol initializers.
        long effectiveLinesOfMaintainableCode = hasSymbolInitializer ? executableLinesOfCode + 1 : executableLinesOfCode;

        return new ComputationalComplexityMetrics(executableLinesOfCode, effectiveLinesOfMaintainableCode, operatorUsageCounts, symbolUsageCounts, constantUsageCounts,
            distinctOperatorKinds, distinctBinaryOperatorKinds, distinctUnaryOperatorKinds, distinctCaseKinds, distinctReferencedSymbols, distinctReferencedConstants);
    }

    internal static ComputationalComplexityMetrics Compute(IOperation operationBlock)
    {
        Counters counters = new();

        // Explicit user applied attribute.
        if ((operationBlock.Kind is OperationKind.None or OperationKind.Attribute) && Counters.HasAnyExplicitExpression(operationBlock))
        {
            counters.AddAttributeExecutableLine();
        }

        foreach (IOperation operation in operationBlock.Descendants())
        {
            counters.AddExecutableLines(operation);

            if (operation.IsImplicit)
            {
                continue;
            }

            if (operation.ConstantValue.HasValue)
            {
                counters.CountConstant(operation);
                continue;
            }

            if (counters.CountSymbolReference(operation))
            {
                continue;
            }

            if (counters.CountSymbolInitializer(operation))
            {
                continue;
            }

            if (counters.CountInvocationAndObjectCreation(operation))
            {
                continue;
            }

            if (counters.CountSpecialOperator(operation))
            {
                continue;
            }

            if (counters.CountCommonOperator(operation))
            {
                continue;
            }

            if (counters.CountOtherOperator(operation))
            {
                continue;
            }

            counters.CountReturn(operation);
        }

        return counters.CreateMetrics();
    }

    internal ComputationalComplexityMetrics Union(ComputationalComplexityMetrics other)
    {
        if (ReferenceEquals(this, Default))
        {
            return other;
        }

        if (ReferenceEquals(other, Default))
        {
            return this;
        }

        return new ComputationalComplexityMetrics(
            executableLinesOfCode: ExecutableLines + other.ExecutableLines,
            effectiveLinesOfMaintainableCode: EffectiveLinesOfCode + other.EffectiveLinesOfCode,
            operatorUsageCounts: TotalOperators + other.TotalOperators,
            symbolUsageCounts: _symbolUsageCounts + other._symbolUsageCounts,
            constantUsageCounts: _constantUsageCounts + other._constantUsageCounts,
            distinctOperatorKinds: _distinctOperatorKinds.Union(other._distinctOperatorKinds),
            distinctBinaryOperatorKinds: _distinctBinaryOperatorKinds.Union(other._distinctBinaryOperatorKinds),
            distinctUnaryOperatorKinds: _distinctUnaryOperatorKinds.Union(other._distinctUnaryOperatorKinds),
            distinctCaseKinds: _distinctCaseKinds.Union(other._distinctCaseKinds),
            distinctReferencedSymbols: _distinctReferencedSymbols.Union(other._distinctReferencedSymbols),
            distinctReferencedConstants: _distinctReferencedConstants.Union(other._distinctReferencedConstants));
    }

    internal bool IsDefault => ReferenceEquals(this, Default);

    /// <summary>
    /// The number of unique operators found. (n1)
    /// </summary>
    internal long DistinctOperators
    {
        get
        {
            int count = _distinctBinaryOperatorKinds.Count;
            if (_distinctBinaryOperatorKinds.Count > 1)
            {
                count += _distinctBinaryOperatorKinds.Count - 1;
            }

            if (_distinctUnaryOperatorKinds.Count > 1)
            {
                count += _distinctUnaryOperatorKinds.Count - 1;
            }

            if (_distinctCaseKinds.Count > 1)
            {
                count += _distinctCaseKinds.Count - 1;
            }

            return count;
        }
    }

    /// <summary>
    /// The number of unique operands found. (n2)
    /// </summary>
    internal long DistinctOperands
        => _distinctReferencedSymbols.Count + _distinctReferencedConstants.Count;

    /// <summary>
    /// The total number of operator usages found. (N1)
    /// </summary>
    internal long TotalOperators { get; }

    /// <summary>
    /// The total number of operand usages found. (N2)
    /// </summary>
    internal long TotalOperands
        => _symbolUsageCounts + _constantUsageCounts;

    internal long Vocabulary // n = n1 + n2
        => DistinctOperators + DistinctOperands;

    internal long Length // N = N1 + N2
        => TotalOperators + TotalOperands;

    internal double Volume // V = N * Log2(n)
        => Length * Math.Max(0.0, Math.Log(Vocabulary, 2));

    /// <summary>
    /// Count of executable lines of code, i.e. basically IOperations parented by IBlockOperation.
    /// </summary>
    internal long ExecutableLines { get; }

    /// <summary>
    /// Count of effective lines of code for computation of maintainability index.
    /// </summary>
    internal long EffectiveLinesOfCode { get; }

    private sealed class Counters
    {
        private long _executableLinesOfCode;
        private long _operatorUsageCounts;
        private long _symbolUsageCounts;
        private long _constantUsageCounts;
        private bool _hasSymbolInitializer;
        private ImmutableHashSet<OperationKind>.Builder? _distinctOperatorKindsBuilder;
        private ImmutableHashSet<BinaryOperatorKind>.Builder? _distinctBinaryOperatorKindsBuilder;
        private ImmutableHashSet<UnaryOperatorKind>.Builder? _distinctUnaryOperatorKindsBuilder;
        private ImmutableHashSet<CaseKind>.Builder? _distinctCaseKindsBuilder;
        private ImmutableHashSet<ISymbol>.Builder? _distinctReferencedSymbolsBuilder;
        private ImmutableHashSet<object>.Builder? _distinctReferencedConstantsBuilder;

        internal void AddAttributeExecutableLine() => _executableLinesOfCode++;

        internal void AddExecutableLines(IOperation operation)
        {
            IOperation? parent = operation.Parent;
            if (parent is null)
            {
                return;
            }

            switch (parent.Kind)
            {
                case OperationKind.Block:
                    {
                        if (HasAnyExplicitExpression(operation))
                        {
                            _executableLinesOfCode++;
                        }

                        break;
                    }

                case OperationKind.FieldInitializer:
                case OperationKind.PropertyInitializer:
                case OperationKind.ParameterInitializer:
                    {
                        if (HasAnyExplicitExpression(operation))
                        {
                            _hasSymbolInitializer = true;
                            _executableLinesOfCode++;
                        }

                        break;
                    }

                case OperationKind.Conditional:
                    {
                        // Nested conditional
                        if (operation.Kind is OperationKind.Conditional && HasAnyExplicitExpression(operation))
                        {
                            _executableLinesOfCode++;
                        }

                        break;
                    }
            }
        }

        internal void CountConstant(IOperation operation)
        {
            _constantUsageCounts++;
            Add(ref _distinctReferencedConstantsBuilder, operation.ConstantValue.Value ?? _nullConstantPlaceholder);
        }

        internal bool CountSymbolReference(IOperation operation)
        {
            switch (operation.Kind)
            {
                // Symbol references.
                case OperationKind.LocalReference:
                    {
                        CountOperand(((ILocalReferenceOperation)operation).Local);
                        return true;
                    }

                case OperationKind.ParameterReference:
                    {
                        CountOperand(((IParameterReferenceOperation)operation).Parameter);
                        return true;
                    }

                case OperationKind.FieldReference:
                case OperationKind.MethodReference:
                case OperationKind.PropertyReference:
                case OperationKind.EventReference:
                    {
                        CountOperator(operation);
                        CountOperand(((IMemberReferenceOperation)operation).Member);
                        return true;
                    }

                default:
                    return false;
            }
        }

        internal bool CountSymbolInitializer(IOperation operation)
        {
            switch (operation.Kind)
            {
                // Symbol initializers.
                case OperationKind.FieldInitializer:
                    {
                        foreach (IFieldSymbol field in ((IFieldInitializerOperation)operation).InitializedFields)
                        {
                            CountOperator(operation);
                            CountOperand(field);
                        }

                        return true;
                    }

                case OperationKind.PropertyInitializer:
                    {
                        foreach (IPropertySymbol property in ((IPropertyInitializerOperation)operation).InitializedProperties)
                        {
                            CountOperator(operation);
                            CountOperand(property);
                        }

                        return true;
                    }

                case OperationKind.ParameterInitializer:
                    {
                        CountOperator(operation);
                        CountOperand(((IParameterInitializerOperation)operation).Parameter);
                        return true;
                    }

                case OperationKind.VariableInitializer:
                    {
                        CountOperator(operation);

                        // We count the operand in the variable declarator.
                        return true;
                    }

                case OperationKind.VariableDeclarator:
                    {
                        IVariableDeclaratorOperation variableDeclarator = (IVariableDeclaratorOperation)operation;
                        if (variableDeclarator.GetVariableInitializer() is not null)
                        {
                            CountOperand(variableDeclarator.Symbol);
                        }

                        return true;
                    }

                default:
                    return false;
            }
        }

        internal bool CountInvocationAndObjectCreation(IOperation operation)
        {
            switch (operation.Kind)
            {
                // Invocations and Object creations.
                case OperationKind.Invocation:
                    {
                        CountOperator(operation);
                        IInvocationOperation invocation = (IInvocationOperation)operation;
                        if (!invocation.TargetMethod.ReturnsVoid)
                        {
                            CountOperand(invocation.TargetMethod);
                        }

                        return true;
                    }

                case OperationKind.ObjectCreation:
                    {
                        CountOperator(operation);
                        CountOperand(((IObjectCreationOperation)operation).Constructor);
                        return true;
                    }

                case OperationKind.DelegateCreation:
                case OperationKind.AnonymousObjectCreation:
                case OperationKind.TypeParameterObjectCreation:
                case OperationKind.DynamicObjectCreation:
                case OperationKind.DynamicInvocation:
                    {
                        CountOperator(operation);
                        return true;
                    }

                default:
                    return false;
            }
        }

        internal bool CountSpecialOperator(IOperation operation)
        {
            switch (operation.Kind)
            {
                // Operators with special operator kinds.
                case OperationKind.BinaryOperator:
                    {
                        CountBinaryOperator(operation, ((IBinaryOperation)operation).OperatorKind);
                        return true;
                    }

                case OperationKind.CompoundAssignment:
                    {
                        CountBinaryOperator(operation, ((ICompoundAssignmentOperation)operation).OperatorKind);
                        return true;
                    }

                case OperationKind.TupleBinaryOperator:
                    {
                        CountBinaryOperator(operation, ((ITupleBinaryOperation)operation).OperatorKind);
                        return true;
                    }

                case OperationKind.UnaryOperator:
                    {
                        CountUnaryOperator(operation, ((IUnaryOperation)operation).OperatorKind);
                        return true;
                    }

                case OperationKind.CaseClause:
                    {
                        ICaseClauseOperation caseClauseOperation = (ICaseClauseOperation)operation;
                        Add(ref _distinctCaseKindsBuilder, caseClauseOperation.CaseKind);
                        if (caseClauseOperation.CaseKind is CaseKind.Relational)
                        {
                            CountBinaryOperator(operation, ((IRelationalCaseClauseOperation)operation).Relation);
                        }
                        else
                        {
                            CountOperator(operation);
                        }

                        return true;
                    }

                default:
                    return false;
            }
        }

        // Mirrors the upstream `ComputationalComplexityMetrics.CountCommonOperator` switch
        // (dotnet/dotnet 47fb725) as a lookup over the exact 18 `OperationKind` labels it accepts.
        private static readonly ImmutableHashSet<OperationKind> _commonOperatorKinds =
        [
            OperationKind.Increment,
            OperationKind.Decrement,
            OperationKind.SimpleAssignment,
            OperationKind.DeconstructionAssignment,
            OperationKind.EventAssignment,
            OperationKind.Coalesce,
            OperationKind.ConditionalAccess,
            OperationKind.Conversion,
            OperationKind.ArrayElementReference,
            OperationKind.Await,
            OperationKind.NameOf,
            OperationKind.SizeOf,
            OperationKind.TypeOf,
            OperationKind.AddressOf,
            OperationKind.MemberInitializer,
            OperationKind.IsType,
            OperationKind.IsPattern,
            OperationKind.Parenthesized,
        ];

        internal bool CountCommonOperator(IOperation operation)
        {
            // Other common operators.
            if (!_commonOperatorKinds.Contains(operation.Kind))
            {
                return false;
            }

            CountOperator(operation);
            return true;
        }

        internal bool CountOtherOperator(IOperation operation)
        {
            switch (operation.Kind)
            {
                // Following are considered operators for now, but we may want to revisit.
                case OperationKind.ArrayCreation:
                case OperationKind.ArrayInitializer:
                case OperationKind.DynamicMemberReference:
                case OperationKind.DynamicIndexerAccess:
                case OperationKind.Tuple:
                case OperationKind.Lock:
                case OperationKind.Using:
                case OperationKind.Throw:
                case OperationKind.RaiseEvent:
                case OperationKind.InterpolatedString:
                    {
                        CountOperator(operation);
                        return true;
                    }

                default:
                    return false;
            }
        }

        internal void CountReturn(IOperation operation)
        {
            switch (operation.Kind)
            {
                // Return value.
                case OperationKind.Return:
                case OperationKind.YieldBreak:
                case OperationKind.YieldReturn:
                    {
                        if (((IReturnOperation)operation).ReturnedValue is not null)
                        {
                            CountOperator(operation);
                        }

                        break;
                    }
            }
        }

        internal ComputationalComplexityMetrics CreateMetrics()
        {
            return Create(_executableLinesOfCode, _operatorUsageCounts, _symbolUsageCounts, _constantUsageCounts, _hasSymbolInitializer,
                _distinctOperatorKindsBuilder is not null ? _distinctOperatorKindsBuilder.ToImmutable() : [],
                _distinctBinaryOperatorKindsBuilder is not null ? _distinctBinaryOperatorKindsBuilder.ToImmutable() : [],
                _distinctUnaryOperatorKindsBuilder is not null ? _distinctUnaryOperatorKindsBuilder.ToImmutable() : [],
                _distinctCaseKindsBuilder is not null ? _distinctCaseKindsBuilder.ToImmutable() : [],
                _distinctReferencedSymbolsBuilder is not null ? _distinctReferencedSymbolsBuilder.ToImmutable() : [],
                _distinctReferencedConstantsBuilder is not null ? _distinctReferencedConstantsBuilder.ToImmutable() : []);
        }

        internal static bool HasAnyExplicitExpression(IOperation operation)
        {
            // Check if all descendants are either implicit or are explicit non-branch, non-attribute operations with no constant value or type, indicating it is not user written code.
            return !operation.DescendantsAndSelf().All(o => o.IsImplicit || (!o.ConstantValue.HasValue && o.Type is null && o.Kind is not (OperationKind.Branch or OperationKind.Attribute)));
        }

        private void CountOperator(IOperation operation)
        {
            _operatorUsageCounts++;
            Add(ref _distinctOperatorKindsBuilder, operation.Kind);
        }

        private void CountOperand(ISymbol? symbol)
        {
            if (symbol is null)
            {
                return;
            }

            _symbolUsageCounts++;
            Add(ref _distinctReferencedSymbolsBuilder, symbol, SymbolEqualityComparer.Default);
        }

        private void CountBinaryOperator(IOperation operation, BinaryOperatorKind operatorKind)
        {
            CountOperator(operation);
            Add(ref _distinctBinaryOperatorKindsBuilder, operatorKind);
        }

        private void CountUnaryOperator(IOperation operation, UnaryOperatorKind operatorKind)
        {
            CountOperator(operation);
            Add(ref _distinctUnaryOperatorKindsBuilder, operatorKind);
        }

        // The one distinct-set element: the set's builder created on the
        // first element of its kind, the element added after.
        private static void Add<T>(ref ImmutableHashSet<T>.Builder? builder, T value, IEqualityComparer<T>? comparer = null)
        {
            builder ??= ImmutableHashSet.CreateBuilder<T>(comparer);
            _ = builder.Add(value);
        }
    }
}
