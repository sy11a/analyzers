using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ManifestSet
{
    public ManifestSet(string name, ImmutableArray<ManifestAllowEntry> allow, ImmutableArray<string> deny)
    {
        Name = name;
        Allow = allow.IsDefault ? [] : allow;
        Deny = deny.IsDefault ? [] : deny;
    }

    public string Name { get; }

    public ImmutableArray<ManifestAllowEntry> Allow { get; }

    public ImmutableArray<string> Deny { get; }
}
