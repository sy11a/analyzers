// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

public abstract partial class CodeMetricData
{
    private sealed class EventMetricData : CodeMetricData
    {
        internal EventMetricData(
            IEventSymbol symbol,
            int maintainabilityIndex,
            ComputationalComplexityMetrics computationalComplexityMetrics,
            ImmutableHashSet<INamedTypeSymbol> coupledNamedTypes,
            long linesOfCode,
            int cyclomaticComplexity,
            int? depthOfInheritance,
            ImmutableArray<CodeMetricData> children)
            : base(symbol, maintainabilityIndex, computationalComplexityMetrics, coupledNamedTypes,
                  linesOfCode, cyclomaticComplexity, depthOfInheritance, children)
        {
        }

        internal static EventMetricData Compute(IEventSymbol @event, MetricsContext context)
        {
            (ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder, long linesOfCode, int cyclomaticComplexity, ComputationalComplexityMetrics computationalComplexityMetrics) =
                MetricsHelper.MeasureMember(@event, context);
            MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, @event.Type);

            ImmutableArray<CodeMetricData> children = Compute(GetAccessors(@event), context);
            int maintainabilityIndexTotal = 0;
            foreach (CodeMetricData child in children)
            {
                MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, child.CoupledNamedTypes);
                maintainabilityIndexTotal += child.MaintainabilityIndex;
                cyclomaticComplexity += child.CyclomaticComplexity;
                computationalComplexityMetrics = computationalComplexityMetrics.Union(child.ComputationalComplexityMetrics);
            }

            int? depthOfInheritance = null;
            int maintainabilityIndex = !children.IsEmpty ? MetricsHelper.GetAverageRoundedMetricValue(maintainabilityIndexTotal, children.Length) : 100;
            MetricsHelper.RemoveContainingTypes(@event, coupledTypesBuilder);

            return new EventMetricData(@event, maintainabilityIndex, computationalComplexityMetrics,
                coupledTypesBuilder.ToImmutable(), linesOfCode, cyclomaticComplexity, depthOfInheritance, children);
        }

        private static IEnumerable<IMethodSymbol> GetAccessors(IEventSymbol @event)
        {
            IMethodSymbol?[] accessors = [@event.AddMethod, @event.RemoveMethod, @event.RaiseMethod];
            return accessors.OfType<IMethodSymbol>();
        }
    }
}
