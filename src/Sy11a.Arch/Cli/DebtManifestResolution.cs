using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// The manifest the run is updating: its on-disk path, the repository
// root it lives in (the boundary of the depth of inheritance) and the
// parsed content. The path is the original argument; the
// `ArchitectureManifest` is the parsed shape, used to filter the entries
// that belong to loaded projects (the splitter) and to give the
// re-evaluator something to look up.
internal sealed record DebtManifestResolution(string ManifestPath, string RepositoryRoot, ArchitectureManifest Manifest);
