namespace Sy11a.Arch.Cli;

// One project's validated, recorded evaluation (#1369 S2b): Error is the
// child's neutralised evaluation failure; then the lists are empty.
internal sealed record RecordedProjectEntry(
    string? Error,
    IReadOnlyList<EvaluatedProjectReference> References,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Items);
