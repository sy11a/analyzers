namespace Sy11a.Gate;

// One logged task-input parameter: the parameter name and the items that were passed.
public sealed record BuildEvidenceTaskParameter(
    string Name,
    IReadOnlyList<BuildEvidenceItem> Items);
