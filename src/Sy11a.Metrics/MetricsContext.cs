// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

public sealed class MetricsContext
{
    private readonly SemanticModelProvider _semanticModelProvider;
    private readonly ImmutableHashSet<ISymbol> _systemSymbols;

    /// <summary>
    /// Initializes a new instance of the <see cref="MetricsContext"/> class.
    /// </summary>
    /// <param name="compilation">The compilation to compute code metrics for.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <param name="isExcludedFromInheritanceCount">
    /// Decides which base types the depth of inheritance skips; <see langword="null"/> mirrors CA1501's default
    /// <c>N:System</c> exclusion (types in namespace <c>System</c> or under it, matched as upstream
    /// <c>SymbolNamesWithValueOption</c> does), unlike the upstream library, which excludes nothing.
    /// </param>
    /// <param name="isOutsideRepository">
    /// Decides which base types end the walk of the depth of inheritance; a base for which the delegate returns
    /// <see langword="true"/> still counts as one level, but its own bases are not walked, so a chain the caller
    /// does not own (a package or the framework) can no longer carry a type over the limit.
    /// <see langword="null"/> means nothing is outside (every base is walked).
    /// </param>
    public MetricsContext(Compilation compilation, CancellationToken cancellationToken, Func<INamedTypeSymbol, bool>? isExcludedFromInheritanceCount = null, Func<INamedTypeSymbol, bool>? isOutsideRepository = null)
    {
        Compilation = compilation;
        CompilerGeneratedAttribute = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.CompilerGeneratedAttribute");
        GeneratedCodeAttribute = compilation.GetTypeByMetadataName("System.CodeDom.Compiler.GeneratedCodeAttribute");
        CancellationToken = cancellationToken;
        IsExcludedFromInheritanceCountFunc = isExcludedFromInheritanceCount ?? DefaultIsExcludedFromInheritanceCount;
        IsOutsideRepositoryFunc = isOutsideRepository ?? NothingIsOutsideRepository;
        ImmutableHashSet<ISymbol>.Builder systemSymbolsBuilder = ImmutableHashSet.CreateBuilder<ISymbol>(SymbolEqualityComparer.Default);
        foreach (ISymbol symbol in DocumentationCommentId.GetSymbolsForDeclarationId("N:System", compilation))
        {
            if (symbol is INamespaceSymbol namespaceSymbol &&
                namespaceSymbol.ConstituentNamespaces.Length > 1)
            {
                foreach (INamespaceSymbol constituentNamespace in namespaceSymbol.ConstituentNamespaces)
                {
                    _ = systemSymbolsBuilder.Add(constituentNamespace);
                }
            }

            _ = systemSymbolsBuilder.Add(symbol);
        }

        _systemSymbols = systemSymbolsBuilder.ToImmutable();
        _semanticModelProvider = new SemanticModelProvider(compilation);
    }

    internal Compilation Compilation { get; }

    internal INamedTypeSymbol? CompilerGeneratedAttribute { get; }

    internal INamedTypeSymbol? GeneratedCodeAttribute { get; }

    internal CancellationToken CancellationToken { get; }

    internal Func<INamedTypeSymbol, bool> IsExcludedFromInheritanceCountFunc { get; }

    internal Func<INamedTypeSymbol, bool> IsOutsideRepositoryFunc { get; }

    private static bool NothingIsOutsideRepository(INamedTypeSymbol symbol) => false;

    internal SemanticModel GetSemanticModel(SyntaxNode node)
        => _semanticModelProvider.GetSemanticModel(node);

    private bool DefaultIsExcludedFromInheritanceCount(ISymbol symbol)
    {
        while (symbol is not null)
        {
            if (_systemSymbols.Contains(symbol))
            {
                return true;
            }

            symbol = symbol.ContainingSymbol;
        }

        return false;
    }
}
