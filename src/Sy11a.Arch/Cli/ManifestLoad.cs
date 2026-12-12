using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// Result of reading `architecture.yaml`: the parsed manifest, ready for
// the diagram command to render.
internal sealed record ManifestLoad(ArchitectureManifest Manifest);
