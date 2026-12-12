namespace Sy11a.Arch.Cli;

// One row of the change-coupling table (case 0004 R-050, code-maat
// `coupling` analysis). Paths are repository-relative (`/`) and forward-
// slashes only.
internal sealed record Pair(string PathA, string PathB, int Shared, int RevsA, int RevsB, int Degree);
