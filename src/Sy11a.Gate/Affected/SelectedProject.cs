namespace Sy11a.Gate.Affected;

public sealed record SelectedProject(
    string Name,
    string FullPath,
    SelectionReason Reason,
    string? Via);
