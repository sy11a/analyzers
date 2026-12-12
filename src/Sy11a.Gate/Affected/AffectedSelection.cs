namespace Sy11a.Gate.Affected;

public sealed record AffectedSelection(
    AffectedKind Kind,
    IReadOnlyList<SelectedProject> Projects,
    string? FullReason);
