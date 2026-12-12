namespace Sy11a.Test.Mutation;

// The four counters the JSON output's `counts` block carries (R-091).
// Plain record next to `MutateOutput` so the writer can stay in
// the root namespace without taking a dependency on `Cli`.
internal sealed record SurvivorCounts(
    int SurvivedMutants,
    int SurvivedLines,
    int DroppedByCap,
    int NoFastTest);
