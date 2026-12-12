using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ManifestLayer
{
    public ManifestLayer(
        string name,
        ImmutableArray<NamespacePattern> namespaces,
        ImmutableArray<string> deny,
        ImmutableArray<string> shapes)
    {
        Name = name;
        Namespaces = namespaces.IsDefault ? [] : namespaces;
        Deny = deny.IsDefault ? [] : deny;
        Shapes = shapes.IsDefault ? [] : shapes;
    }

    public string Name { get; }

    public ImmutableArray<NamespacePattern> Namespaces { get; }

    public ImmutableArray<string> Deny { get; }

    public ImmutableArray<string> Shapes { get; }
}
