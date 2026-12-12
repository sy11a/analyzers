// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

public abstract partial class CodeMetricData
{
    private sealed class NamedTypeMetricData : CodeMetricData
    {
        internal NamedTypeMetricData(
            INamedTypeSymbol symbol,
            int maintainabilityIndex,
            ComputationalComplexityMetrics computationalComplexityMetrics,
            ImmutableHashSet<INamedTypeSymbol> coupledNamedTypes,
            long linesOfCode,
            int cyclomaticComplexity,
            int? depthOfInheritance,
            ImmutableArray<CodeMetricData> children)
            : base(symbol, maintainabilityIndex, computationalComplexityMetrics,
                  coupledNamedTypes, linesOfCode, cyclomaticComplexity, depthOfInheritance, children)
        {
        }

        internal static NamedTypeMetricData Compute(INamedTypeSymbol namedType, MetricsContext context)
        {
            IEnumerable<ISymbol> members = GetMembers(namedType);
            ImmutableArray<CodeMetricData> children = Compute(members, context);
            return ComputeFromChildren(namedType, children, context);
        }

        private static IEnumerable<ISymbol> GetMembers(INamedTypeSymbol namedType)
        {
            // Compat: Filter out nested types as they are children of most closest containing namespace.
            IEnumerable<ISymbol> members = namedType.GetMembers().Where(m => m.Kind is not SymbolKind.NamedType);

            // Filter out accessors as they are children of their associated symbols, for which we generate a separate node.
            return members.Where(m => m.Kind is not SymbolKind.Method || ((IMethodSymbol)m).AssociatedSymbol is null);
        }

        private static NamedTypeMetricData ComputeFromChildren(INamedTypeSymbol namedType, ImmutableArray<CodeMetricData> children, MetricsContext context)
        {
            ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder = MetricsHelper.CreateCoupledTypesBuilder();
            ImmutableArray<SyntaxReference> declarations = namedType.DeclaringSyntaxReferences;
            (int cyclomaticComplexity, ComputationalComplexityMetrics computationalComplexityMetrics) =
                MetricsHelper.ComputeCoupledTypesAndComplexityExcludingMemberDecls(declarations, namedType, coupledTypesBuilder, context);

            // Heuristic to prevent simple fields (no initializer or simple initializer) from skewing the complexity.
            ImmutableHashSet<IFieldSymbol> filteredFieldsForComplexity = GetFilteredFieldsForComplexity(children);

            int effectiveChildrenCountForComplexity = 0;
            int singleEffectiveChildMaintainabilityIndex = -1;
            foreach (CodeMetricData child in children)
            {
                MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, child.CoupledNamedTypes);

                if (child.Symbol.Kind is not SymbolKind.Field ||
                    filteredFieldsForComplexity.Contains((IFieldSymbol)child.Symbol))
                {
                    singleEffectiveChildMaintainabilityIndex = effectiveChildrenCountForComplexity is 0 && computationalComplexityMetrics.IsDefault
                        ? child.MaintainabilityIndex
                        : -1;
                    effectiveChildrenCountForComplexity++;
                    cyclomaticComplexity += child.CyclomaticComplexity;
                    computationalComplexityMetrics = computationalComplexityMetrics.Union(child.ComputationalComplexityMetrics);
                }
            }

            if (cyclomaticComplexity is 0 && !namedType.IsStatic)
            {
                // Empty named type, account for implicit constructor.
                cyclomaticComplexity = 1;
            }

            int depthOfInheritance = CalculateDepthOfInheritance(namedType, context.IsExcludedFromInheritanceCountFunc, context.IsOutsideRepositoryFunc);
            long linesOfCode = MetricsHelper.GetLinesOfCode(declarations, namedType, context);
            int maintainabilityIndex = singleEffectiveChildMaintainabilityIndex is not -1
                ? singleEffectiveChildMaintainabilityIndex
                : CalculateMaintainabilityIndex(computationalComplexityMetrics, cyclomaticComplexity, effectiveChildrenCountForComplexity);
            MetricsHelper.RemoveContainingTypes(namedType, coupledTypesBuilder);

            return new NamedTypeMetricData(namedType, maintainabilityIndex, computationalComplexityMetrics,
                coupledTypesBuilder.ToImmutable(), linesOfCode, cyclomaticComplexity, depthOfInheritance, children);
        }

        private static ImmutableHashSet<IFieldSymbol> GetFilteredFieldsForComplexity(ImmutableArray<CodeMetricData> children)
        {
            ImmutableHashSet<IFieldSymbol>.Builder? builder = null;
            IEnumerable<CodeMetricData> orderedFieldDatas = children.Where(c => c.Symbol.Kind is SymbolKind.Field).OrderBy(c => c.MaintainabilityIndex);
            int indexThreshold = 99;
            foreach (CodeMetricData fieldData in orderedFieldDatas)
            {
                if (fieldData.MaintainabilityIndex > indexThreshold)
                {
                    break;
                }

                builder ??= ImmutableHashSet.CreateBuilder<IFieldSymbol>(SymbolEqualityComparer.Default);
                _ = builder.Add((IFieldSymbol)fieldData.Symbol);
                indexThreshold -= 4;
            }

            return builder?.ToImmutable() ?? [];
        }

        private static int CalculateDepthOfInheritance(INamedTypeSymbol namedType, Func<INamedTypeSymbol, bool> isExcludedFromInheritanceCount, Func<INamedTypeSymbol, bool> isOutsideRepository)
        {
            switch (namedType.TypeKind)
            {
                case TypeKind.Class:
                case TypeKind.Interface:
                    {
                        int depth = 0;
                        INamedTypeSymbol? parent = namedType.BaseType;
                        while (parent is not null && !isExcludedFromInheritanceCount(parent))
                        {
                            depth++;
                            if (isOutsideRepository(parent))
                            {
                                // The first base the repository does not own counts as one level and its own
                                // bases are not walked: the chain above it is not the repository's to flatten.
                                break;
                            }

                            parent = parent.BaseType;
                        }

                        return depth;
                    }

                case TypeKind.Struct:
                case TypeKind.Enum:
                case TypeKind.Delegate:
                    {
                        // Compat: For structs, enums and delegates, we consider the depth to be 1.
                        return 1;
                    }

                default:
                    return 0;
            }
        }

        private static int CalculateMaintainabilityIndex(
            ComputationalComplexityMetrics computationalComplexityMetrics,
            int cyclomaticComplexity,
            int effectiveChildrenCount)
        {
            double avgComputationalComplexityVolume = 1.0;
            double avgEffectiveLinesOfCode = 0.0;
            double avgCyclomaticComplexity = 0.0;

            if (effectiveChildrenCount > 0)
            {
                avgComputationalComplexityVolume = computationalComplexityMetrics.Volume / effectiveChildrenCount;
                avgEffectiveLinesOfCode = (double)computationalComplexityMetrics.EffectiveLinesOfCode / effectiveChildrenCount;
                avgCyclomaticComplexity = (double)cyclomaticComplexity / effectiveChildrenCount;
            }

            double logAvgComputationalComplexityVolume = Math.Max(0.0, Math.Log(avgComputationalComplexityVolume)); // avoid Log(0) = -Infinity
            double logAvgLinesOfCode = Math.Max(0.0, Math.Log(avgEffectiveLinesOfCode)); // avoid Log(0) = -Infinity
            return MetricsHelper.NormalizeAndRoundMaintainabilityIndex(171 - (5.2 * logAvgComputationalComplexityVolume) - (0.23 * avgCyclomaticComplexity) - (16.2 * logAvgLinesOfCode));
        }
    }
}
