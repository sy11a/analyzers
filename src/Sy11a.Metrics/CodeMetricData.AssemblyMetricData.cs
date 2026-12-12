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

public abstract partial class CodeMetricData
{
    private sealed class AssemblyMetricData : CodeMetricData
    {
        private AssemblyMetricData(
            IAssemblySymbol symbol,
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

        internal static AssemblyMetricData Compute(IAssemblySymbol assembly, MetricsContext context)
        {
            ImmutableArray<CodeMetricData> children = Compute(GetChildSymbols(assembly), context);
            return ComputeFromChildren(assembly, children, context);
        }

        private static AssemblyMetricData ComputeFromChildren(IAssemblySymbol assembly, ImmutableArray<CodeMetricData> children, MetricsContext context)
        {
            ImmutableHashSet<INamedTypeSymbol>.Builder coupledTypesBuilder = MetricsHelper.CreateCoupledTypesBuilder();
            long linesOfCode = 0;
            int maintainabilityIndexTotal = 0;
            int cyclomaticComplexity = 0;
            int depthOfInheritance = 0;
            int grandChildCount = 0;

            foreach (CodeMetricData child in children)
            {
                MetricsHelper.AddCoupledNamedTypes(coupledTypesBuilder, context, child.CoupledNamedTypes);
                linesOfCode += child.SourceLines;
                cyclomaticComplexity += child.CyclomaticComplexity;
                depthOfInheritance = Math.Max(child.DepthOfInheritance.GetValueOrDefault(), depthOfInheritance);

                // Compat: Maintainability index of an assembly is computed based on the values of types, not namespace children.
                Debug.Assert(child.Symbol.Kind is SymbolKind.Namespace);
                Debug.Assert(!child.Children.IsEmpty);
                Debug.Assert(child.Children.All(grandChild => grandChild.Symbol.Kind is SymbolKind.NamedType));
                maintainabilityIndexTotal += child.MaintainabilityIndex * child.Children.Length;
                grandChildCount += child.Children.Length;
            }

            int maintainabilityIndex = grandChildCount > 0 ? MetricsHelper.GetAverageRoundedMetricValue(maintainabilityIndexTotal, grandChildCount) : 100;
            return new AssemblyMetricData(assembly, maintainabilityIndex,
                coupledTypesBuilder.ToImmutable(), linesOfCode, cyclomaticComplexity, depthOfInheritance, children);
        }

        private static ImmutableArray<INamespaceOrTypeSymbol> GetChildSymbols(IAssemblySymbol assembly)
        {
            // Compat: We only create child nodes for namespaces which have at least one type member.
            bool includeGlobalNamespace = false;
            HashSet<INamespaceSymbol> namespacesWithTypeMember = [];

            processNamespace(assembly.GlobalNamespace);

            ImmutableArray<INamespaceOrTypeSymbol>.Builder builder = ImmutableArray.CreateBuilder<INamespaceOrTypeSymbol>();

            if (includeGlobalNamespace)
            {
                builder.Add(assembly.GlobalNamespace);
            }

            builder.AddRange(namespacesWithTypeMember.OrderBy(ns => ns.ToDisplayString(), StringComparer.CurrentCulture));

            return builder.ToImmutable();

            void processNamespace(INamespaceSymbol @namespace)
            {
                foreach (INamespaceOrTypeSymbol child in @namespace.GetMembers())
                {
                    if (child.Kind is SymbolKind.Namespace)
                    {
                        processNamespace((INamespaceSymbol)child);
                    }
                    else if (@namespace.IsGlobalNamespace)
                    {
                        includeGlobalNamespace = true;
                    }
                    else if (!child.IsImplicitlyDeclared)
                    {
                        _ = namespacesWithTypeMember.Add(@namespace);
                    }
                }
            }
        }
    }
}
