namespace Sy11a.Test.Mutation;

// One surviving mutant ranked and selected for the report (case 0002 M4, T43,
// R-091). `File` is the repository-relative source path with forward slashes
// (the same form Stryker writes to the JSON report). `StartLine`, `StartColumn`,
// `EndLine`, `EndColumn` are the 1-based location Stryker reported.
// `OriginalText` is the first run's value in input order, the same source
// snippet across every merged run; `CoveringTests` is the ordinal, distinct
// union of the lists from the runs that called this mutant `Survived`, never
// from a `Killed`, `Timeout` or `NoCoverage` run, sorted with
// `StringComparer.Ordinal` so row order does not depend on input order.
// `MethodComplexity` is the cyclomatic complexity of the innermost method the
// mutant's start line falls in (T43), or 0 when no changed method covers it.
internal sealed record SelectedSurvivor(
    string File,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    string Mutator,
    string OriginalText,
    string Replacement,
    IReadOnlyList<string> CoveringTests,
    int MethodComplexity);
