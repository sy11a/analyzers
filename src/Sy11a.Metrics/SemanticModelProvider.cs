// Copyright (c) Microsoft.  All Rights Reserved.  Licensed under the MIT license.
// See LICENSE-dotnet.txt in this project for more information.
// Ported from dotnet/dotnet 47fb725 (SDK 10.0.106 NetAnalyzers), src/Utilities/Compiler/CodeMetrics.

using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace Sy11a.Metrics;

internal sealed class SemanticModelProvider
{
    private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _semanticModelMap;

    internal SemanticModelProvider(Compilation compilation)
    {
        Compilation = compilation;
        _semanticModelMap = new ConcurrentDictionary<SyntaxTree, SemanticModel>();
    }

    internal Compilation Compilation { get; }

    internal SemanticModel GetSemanticModel(SyntaxNode node)
        => _semanticModelMap.GetOrAdd(node.SyntaxTree, tree => Compilation.GetSemanticModel(tree));
}
