using System.Collections.Immutable;

namespace Sy11a.Analyzers.Architecture.Manifest;

public sealed class ManifestParseResult
{
    private ManifestParseResult(ArchitectureManifest? manifest, ImmutableArray<ManifestProblem> problems)
    {
        Manifest = manifest;
        Problems = problems;
    }

    public bool Success => Manifest is not null;

    public ArchitectureManifest? Manifest { get; }

    public ImmutableArray<ManifestProblem> Problems { get; }

    internal static ManifestParseResult FromManifest(ArchitectureManifest manifest) =>
        new(manifest, []);

    internal static ManifestParseResult FromProblems(ImmutableArray<ManifestProblem> problems) =>
        new(manifest: null, problems);
}
