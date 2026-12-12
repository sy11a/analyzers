using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture;

public sealed class ArchitectureAnalysisResult
{
    internal ArchitectureAnalysisResult(ArchitectureManifest? manifest, ImmutableArray<Diagnostic> diagnostics)
    {
        Manifest = manifest;
        Diagnostics = diagnostics;
    }

    public ArchitectureManifest? Manifest { get; }

    public bool ManifestIsValid => Manifest is not null;

    public ImmutableArray<Diagnostic> Diagnostics { get; }
}
