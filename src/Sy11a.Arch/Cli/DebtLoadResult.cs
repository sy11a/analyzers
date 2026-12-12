namespace Sy11a.Arch.Cli;

// The result of loading every target: the deduplicated projects
// (one per assembly name), the `LoadedSolution` each project was
// loaded from (the re-evaluator needs it for analyzer-config
// options).
internal sealed record DebtLoadResult(
    Dictionary<string, LoadedProject> ProjectsByAssembly,
    Dictionary<string, LoadedSolution> SolutionsByProject);