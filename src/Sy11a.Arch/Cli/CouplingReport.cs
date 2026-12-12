namespace Sy11a.Arch.Cli;

// What `ChangeCouplingCalculator.Compute` returns. `GitUnavailable` is true
// when the CLI passed an empty log text (no git repository, or git itself
// failed); the pair list is then empty and the section prints one line.
// `CutOff` / `Trimmed` describe the top-20 trim only.
internal sealed record CouplingReport(IReadOnlyList<Pair> Pairs, int TotalEntities, bool GitUnavailable, int CutOff, int Trimmed);
