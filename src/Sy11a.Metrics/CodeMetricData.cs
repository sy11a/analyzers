// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

/// <summary>
/// Code analysis metrics data.
/// See https://learn.microsoft.com/visualstudio/code-quality/code-metrics-values for more details
/// </summary>
public abstract partial class CodeMetricData
{
    private protected CodeMetricData(
        ISymbol symbol,
        int maintainabilityIndex,
        ComputationalComplexityMetrics computationalComplexityMetrics,
        ImmutableHashSet<INamedTypeSymbol> coupledNamedTypes,
        long linesOfCode,
        int cyclomaticComplexity,
        int? depthOfInheritance,
        ImmutableArray<CodeMetricData> children)
    {
        Debug.Assert(
            symbol.Kind is SymbolKind.Assembly or
            SymbolKind.Namespace or
            SymbolKind.NamedType or
            SymbolKind.Method or
            SymbolKind.Field or
            SymbolKind.Event or
            SymbolKind.Property);
        Debug.Assert((depthOfInheritance is not null) == (symbol.Kind is SymbolKind.Assembly or SymbolKind.Namespace or SymbolKind.NamedType));

        long executableLines = !computationalComplexityMetrics.IsDefault
            ? computationalComplexityMetrics.ExecutableLines
            : children.Sum(c => c.ExecutableLines);

        Symbol = symbol;
        MaintainabilityIndex = maintainabilityIndex;
        ComputationalComplexityMetrics = computationalComplexityMetrics;
        CoupledNamedTypes = coupledNamedTypes;
        SourceLines = linesOfCode;
        ExecutableLines = executableLines;
        CyclomaticComplexity = cyclomaticComplexity;
        DepthOfInheritance = depthOfInheritance;
        Children = children;
    }

    /// <summary>
    /// Symbol corresponding to the metric data.
    /// </summary>
    public ISymbol Symbol { get; }

    internal ComputationalComplexityMetrics ComputationalComplexityMetrics { get; }

    /// <summary>
    /// Indicates an index value between 0 and 100 that represents the relative ease of maintaining the code.
    /// A high value means better maintainability.
    /// </summary>
    public int MaintainabilityIndex { get; }

    /// <summary>
    /// Indicates the coupling to unique named types through parameters, local variables, return types, method calls,
    /// generic or template instantiations, base classes, interface implementations, fields defined on external types, and attribute decoration.
    /// Good software design dictates that types and methods should have high cohesion and low coupling.
    /// High coupling indicates a design that is difficult to reuse and maintain because of its many interdependencies on other types.
    /// </summary>
    public ImmutableHashSet<INamedTypeSymbol> CoupledNamedTypes { get; }

    /// <summary>
    /// Indicates the exact number of lines in source code file.
    /// </summary>
    public long SourceLines { get; }

    /// <summary>
    /// Indicates the approximate number of executable statements/lines in code.
    /// The count is based on the executable <see cref="IOperation"/>s in code and is therefore not the exact number of lines in the source code file.
    /// A high count might indicate that a type or method is trying to do too much work and should be split up.
    /// It might also indicate that the type or method might be hard to maintain.
    /// </summary>
    public long ExecutableLines { get; }

    /// <summary>
    /// Measures the structural complexity of the code.
    /// It is created by calculating the number of different code paths in the flow of the program.
    /// A program that has complex control flow requires more tests to achieve good code coverage and is less maintainable.
    /// </summary>
    public int CyclomaticComplexity { get; }

    /// <summary>
    /// Indicates the number of different classes that inherit from one another, all the way back to the base class.
    /// Depth of Inheritance is similar to class coupling in that a change in a base class can affect any of its inherited classes.
    /// The higher this number, the deeper the inheritance and the higher the potential for base class modifications to result in a breaking change.
    /// For Depth of Inheritance, a low value is good and a high value is bad.
    /// </summary>
    public int? DepthOfInheritance { get; }

    /// <summary>
    /// Array of code metrics data for symbolic children of <see cref="Symbol"/>, if any.
    /// </summary>
    public ImmutableArray<CodeMetricData> Children { get; }

    /// <summary>
    /// Computes <see cref="CodeMetricData"/> for the given <paramref name="context"/>.
    /// </summary>
    public static CodeMetricData Compute(MetricsContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        return Compute(context.Compilation.Assembly, context);
    }

    /// <summary>
    /// Computes <see cref="CodeMetricData"/> for the given <paramref name="symbol"/> from the given <paramref name="context"/>.
    /// </summary>
    public static CodeMetricData Compute(ISymbol symbol, MetricsContext context)
    {
        if (symbol is null)
        {
            throw new ArgumentNullException(nameof(symbol));
        }

        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.CancellationToken.ThrowIfCancellationRequested();

        return symbol.Kind switch
        {
            SymbolKind.Assembly => AssemblyMetricData.Compute((IAssemblySymbol)symbol, context),

            SymbolKind.Namespace => NamespaceMetricData.Compute((INamespaceSymbol)symbol, context),

            SymbolKind.NamedType => NamedTypeMetricData.Compute((INamedTypeSymbol)symbol, context),

            SymbolKind.Method => MethodMetricData.Compute((IMethodSymbol)symbol, context),

            SymbolKind.Property => PropertyMetricData.Compute((IPropertySymbol)symbol, context),

            SymbolKind.Field => FieldMetricData.Compute((IFieldSymbol)symbol, context),

            SymbolKind.Event => EventMetricData.Compute((IEventSymbol)symbol, context),

            _ => throw new NotSupportedException(),
        };
    }

    internal static ImmutableArray<CodeMetricData> Compute(IEnumerable<ISymbol> children, MetricsContext context)
    {
        return
            [
                .. from child in children
                    where !child.IsImplicitlyDeclared || child is INamespaceSymbol { IsGlobalNamespace: true }
                    select Compute(child, context),
            ];
    }
}
