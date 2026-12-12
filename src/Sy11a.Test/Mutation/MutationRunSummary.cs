namespace Sy11a.Test.Mutation;

// One entry in the JSON `runs` array (case 0002 M4, R-090, R-093):
// the test project, production project, tier, mutant count, per-status
// counts and the run's mutation score. `Mutants` counts every report
// entry; the score is null when the denominator is 0.
internal sealed record MutationRunSummary(
    string TestProject,
    string ProductionProject,
    string Tier,
    int Mutants,
    int Killed,
    int Survived,
    int NoCoverage,
    int Timeout,
    double? Score)
{
    // Mutants Stryker actually ran: the score's denominator, excluding any `Ignored` mutants.
    public int Tested => Killed + Survived + NoCoverage + Timeout;
}
