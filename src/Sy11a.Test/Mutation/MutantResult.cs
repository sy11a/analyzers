namespace Sy11a.Test.Mutation;

// One mutant: file path (repository-relative with forward slashes so the
// orchestrator's path handling matches the change-set and the graph), the
// 1-based line and column from the JSON report's `location.start/end`, the
// status string as Stryker reports it, the mutator name, the original source
// text the mutant replaced (the span cut from the report's `source`, not the
// location alone), the replacement string Stryker wrote, and the names of
// the covering tests resolved from the report's `coveredBy` ids.
// `CoveringTests` is the empty list when the mutant has no covering tests.
internal sealed record MutantResult(
    string File,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    string Status,
    string Mutator,
    string OriginalText,
    string Replacement,
    IReadOnlyList<string> CoveringTests);
