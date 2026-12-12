using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

internal sealed record UseCollection(
    IReadOnlyList<Use> Uses,
    IReadOnlyList<EdgeUse> Edges,
    ImmutableArray<string> SourceNamespaces)
{
    public static UseCollection Empty { get; } = new(
        Uses: [],
        Edges: [],
        SourceNamespaces: []);
}
