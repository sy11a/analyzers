namespace Sy11a.Arch.Cli;

// The recorded MSBuild evaluation of one project (#1369 S2b): what
// IProjectEvaluation answers - the direct ProjectReference items, the
// properties and the items of RecordedEvaluation's fixed name table.
// Error is the evaluation's failure (then everything else is empty): the
// parent raises it as ProjectEvaluationException when a check asks, as the
// in-process evaluation does.
internal sealed record LoadResultEvaluation(
    string? Error,
    IReadOnlyList<LoadResultEvaluatedReference> References,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyDictionary<string, IReadOnlyList<int>> Items);
