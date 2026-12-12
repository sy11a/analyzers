namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ManifestAllowEntry
{
    public ManifestAllowEntry(string id, NamespacePattern? pattern)
    {
        Id = id;
        Pattern = pattern;
    }

    public string Id { get; }

    public NamespacePattern? Pattern { get; }
}
