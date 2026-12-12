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
    private sealed class NamespaceMetricData : CodeMetricData
    {
        internal NamespaceMetricData(
            INamespaceSymbol symbol,
            int maintainabilityIndex,
            ImmutableHashSet<INamedTypeSymbol> coupledNamedTypes,
            long linesOfCode,
            int cyclomaticComplexity,
            int? depthOfInheritance,
            ImmutableArray<CodeMetricData> children)
            : base(symbol, maintainabilityIndex, ComputationalComplexityMetrics.Default,
                  coupledNamedTypes, linesOfCode, cyclomaticComplexity, depthOfInheritance, children)
        {
        }

        internal static NamespaceMetricData Compute(INamespaceSymbol @namespace, MetricsContext context)
        {
            ImmutableArray<CodeMetricData> children = Compute(GetChildSymbols(@namespace), context);
            return ComputeFromChildren(@namespace, children, context);
        }

        private static NamespaceMetricData ComputeFromChildren(INamespaceSymbol @namespace, ImmutableArray<CodeMetricData> children, MetricsContext context)
        {
            ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder = MetricsHelper.CreateCoupledTypesBuilder();
            int maintainabilityIndexTotal = 0;
            int cyclomaticComplexity = 0;
            int depthOfInheritance = 0;
            long childrenLinesOfCode = 0;

            foreach (CodeMetricData child in children)
            {
                MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, child.CoupledNamedTypes);
                maintainabilityIndexTotal += child.MaintainabilityIndex;
                cyclomaticComplexity += child.CyclomaticComplexity;
                depthOfInheritance = Math.Max(child.DepthOfInheritance.GetValueOrDefault(), depthOfInheritance);

                // Avoid double counting lines for nested types.
                if (child.Symbol.ContainingType is null)
                {
                    childrenLinesOfCode += child.SourceLines;
                }
            }

            long linesOfCode = @namespace.IsImplicitlyDeclared
                ? childrenLinesOfCode
                : MetricsHelper.GetLinesOfCode(@namespace.DeclaringSyntaxReferences, @namespace, context);
            int maintainabilityIndex = !children.IsEmpty ? MetricsHelper.GetAverageRoundedMetricValue(maintainabilityIndexTotal, children.Length) : 100;
            return new NamespaceMetricData(@namespace, maintainabilityIndex,
                coupledTypesBuilder.ToImmutable(), linesOfCode, cyclomaticComplexity, depthOfInheritance, children);
        }

        private static ImmutableArray<INamespaceOrTypeSymbol> GetChildSymbols(INamespaceSymbol @namespace)
        {
            // Compat: Create child nodes for types and nested types within the namespace.
            //         Child namespaces are directly child nodes of assembly.
            HashSet<INamedTypeSymbol> typesInNamespace = [];
            foreach (INamedTypeSymbol typeMember in @namespace.GetTypeMembers())
            {
                processType(typeMember);
            }

            return [.. typesInNamespace.OrderBy(t => t.ToDisplayString(), StringComparer.CurrentCulture)];

            void processType(INamedTypeSymbol namedType)
            {
                _ = typesInNamespace.Add(namedType);
                foreach (INamedTypeSymbol nestedType in namedType.GetTypeMembers())
                {
                    processType(nestedType);
                }
            }
        }
    }
}
