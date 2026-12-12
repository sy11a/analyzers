using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ManifestModule
{
    public ManifestModule(string name, ImmutableArray<NamespacePattern> patterns)
    {
        Name = name;
        Patterns = patterns.IsDefault ? [] : patterns;
    }

    public string Name { get; }

    public ImmutableArray<NamespacePattern> Patterns { get; }
}
