// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

public abstract partial class CodeMetricData
{
    private sealed class FieldMetricData : CodeMetricData
    {
        internal FieldMetricData(
            IFieldSymbol symbol,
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

        internal static FieldMetricData Compute(IFieldSymbol field, MetricsContext context)
        {
            (ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder, long linesOfCode, int cyclomaticComplexity, ComputationalComplexityMetrics computationalComplexityMetrics) =
                MetricsHelper.MeasureMember(field, context);
            MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, field.Type);
            int? depthOfInheritance = null;
            int maintainabilityIndex = CalculateMaintainabilityIndex(computationalComplexityMetrics, cyclomaticComplexity);
            MetricsHelper.RemoveContainingTypes(field, coupledTypesBuilder);

            return new FieldMetricData(field, maintainabilityIndex, computationalComplexityMetrics,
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
