namespace Sy11a.Test.Mutation;

// The output of SurvivorSelector (case 0002 M4, T43, R-091):
// - `Survivors` is the ranked, capped, one-per-line list of selected mutants.
// - `SurvivedMutants` counts the merged survivors before the one-per-line
//   collapse, so it is the number of distinct mutants that failed to be
//   killed across every small and medium test project that drove this run.
// - `SurvivedLines` is the number of entries after that collapse, the number
//   of unique lines the survivors cover.
// - `DroppedByCap` is `SurvivedLines - Survivors.Count`: the lines whose
//   mutants were ranked below the top N (R-091's cap, TestPolicy.MutationSurvivorCap).
//   It is always zero when the cap is above the count.
// - `NoFastTest` is the number of merged mutants every run in which they
//   appear called `NoCoverage`: a mutant that no small or medium test reaches
//   (R-091, "large only" / "no fast test reaches it").
internal sealed record SurvivorSelection(
    IReadOnlyList<SelectedSurvivor> Survivors,
    int SurvivedMutants,
    int SurvivedLines,
    int DroppedByCap,
    int NoFastTest);
