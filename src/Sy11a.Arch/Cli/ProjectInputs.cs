using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

// One project's contribution to the merge: the manifest's entries
// for that project, plus the evaluator's findings for the same
// project. The manifest is split per project here so the merge does
// not have to know which entries belong to which loaded project;
// that split is the caller's job. The provider and the cancellation
// token are the analyzer-config options and the token the measurer
// ran with; the merge reuses them when it has to look up the
// documentation ID of a new finding's symbol (same rule as
// `MetricDebtBuilder`).
internal sealed record ProjectInputs(
    string Project,
    IReadOnlyList<MetricDebtEntry> ManifestEntries,
    ImmutableArray<MetricFinding> Findings,
    AnalyzerConfigOptionsProvider? Provider,
    CancellationToken CancellationToken);