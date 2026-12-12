namespace Sy11a.Test.Mutation;

// One manifest module's per-module mutation score (case 0002 M4,
// R-093): the module name, the ordinal mutant count and the score
// over those mutants. `Score` is null when the module has no mutants
// counted.
internal sealed record MutationModuleScore(
    string Module,
    double? Score,
    int Mutants);
