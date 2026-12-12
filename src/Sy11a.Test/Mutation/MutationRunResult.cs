namespace Sy11a.Test.Mutation;

// One Stryker run's mutants for one production project (case 0002 M4,
// R-091). `Mutants` is in the JSON report's order; that stability is
// what makes the report deterministic.
internal sealed record MutationRunResult(
    string TestProject,
    string ProductionProject,
    string Tier,
    IReadOnlyList<MutantResult> Mutants);
