namespace Sy11a.Analyzers.TestGate;

// One pinned package: the id as the solution spells it, and the version it
// pins.
internal sealed class PinnedPackage
{
    public PinnedPackage(string id, string version)
    {
        Id = id;
        Version = version;
    }

    public string Id { get; }

    public string Version { get; }

    public string DllName => Id + ".dll";
}
