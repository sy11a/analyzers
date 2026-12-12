using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Catalog;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// The argument bundle `PackOutput.BuildForPackDiff` and the section
// builders it calls share (case 0005 P4, R-004). A single record
// keeps `BuildForPackDiff`'s signature short (one parameter object,
// one null check) and replaces a long list of
// `ArgumentNullException.ThrowIfNull` calls that would otherwise
// repeat the pattern the test `report` and `gate` types already use.
// The fields are non-nullable reference types, so no per-field checks
// are needed.
//
// `RepositoryRoot` is the repository the pack describes; it is the
// boundary of the depth of inheritance the metric section measures
// with. It is never null: the pack always runs inside a repository, so
// the boundary is always known.
internal sealed record PackDiffInputs(
    TouchedSet Touched,
    ArchitectureManifest Manifest,
    RuleEngine Engine,
    IReadOnlyList<CloneRow> AdvisoryClones,
    IReadOnlyList<StructuralCandidate> StructuralCandidates,
    IReadOnlyList<PackItem> UnmarkedShapes,
    IReadOnlyList<CatalogEntry> CatalogEntries,
    LoadedSolution Loaded,
    string BaseRef,
    string BaseSha,
    bool ProfileMode,
    string RepositoryRoot);