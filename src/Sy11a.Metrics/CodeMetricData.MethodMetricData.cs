// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

public abstract partial class CodeMetricData
{
    private sealed class MethodMetricData : CodeMetricData
    {
        internal MethodMetricData(
            IMethodSymbol symbol,
            int maintainabilityIndex,
            ComputationalComplexityMetrics computationalComplexityMetrics,
            ImmutableHashSet<INamedTypeSymbol> coupledNamedTypes,
            long linesOfCode,
            int cyclomaticComplexity,
            int? depthOfInheritance)
            : base(symbol, maintainabilityIndex, computationalComplexityMetrics, coupledNamedTypes,
                  linesOfCode, cyclomaticComplexity, depthOfInheritance, children: [])
        {
        }

        internal static MethodMetricData Compute(IMethodSymbol method, MetricsContext context)
        {
            (ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder, long linesOfCode, int cyclomaticComplexity, ComputationalComplexityMetrics computationalComplexityMetrics) =
                MetricsHelper.MeasureMember(method, context);
            MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, method.Parameters);
            if (!method.ReturnsVoid)
            {
                MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, method.ReturnType);
            }

            int? depthOfInheritance = null;
            int maintainabilityIndex = CalculateMaintainabilityIndex(computationalComplexityMetrics, cyclomaticComplexity);
            MetricsHelper.RemoveContainingTypes(method, coupledTypesBuilder);

            if (cyclomaticComplexity is 0)
            {
                // Empty method, such as auto-generated accessor.
                cyclomaticComplexity = 1;
            }

            return new MethodMetricData(method, maintainabilityIndex, computationalComplexityMetrics,
                coupledTypesBuilder.ToImmutable(), linesOfCode, cyclomaticComplexity, depthOfInheritance);
        }

        private static int CalculateMaintainabilityIndex(ComputationalComplexityMetrics computationalComplexityMetrics, int cyclomaticComplexity)
        {
            double computationalComplexityVolume = Math.Max(0.0, Math.Log(computationalComplexityMetrics.Volume)); // avoid Log(0) = -Infinity
            double logEffectiveLinesOfCode = Math.Max(0.0, Math.Log(computationalComplexityMetrics.EffectiveLinesOfCode)); // avoid Log(0) = -Infinity
            return MetricsHelper.NormalizeAndRoundMaintainabilityIndex(171 - (5.2 * computationalComplexityVolume) - (0.23 * cyclomaticComplexity) - (16.2 * logEffectiveLinesOfCode));
        }
    }
}
