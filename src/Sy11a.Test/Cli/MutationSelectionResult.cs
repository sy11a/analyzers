using Sy11a.Test.Mutation;

namespace Sy11a.Test.Cli;

// The selection step's typed return. Lives next to
// `MutationSelectionStep` so the Cli caller can hold it without
// taking a type dependency on the writer.
internal sealed record MutationSelectionResult(
    IReadOnlyList<SelectedSurvivor> Survivors,
    SurvivorCounts Counts,
    IReadOnlyList<string> Notes,
    IReadOnlyList<MutationRunSummary> RunSummaries,
    IReadOnlyList<MutationModuleScore> ModuleScores,
    IReadOnlyList<string> SkippedLarge);
