namespace Sy11a.Gate;

public sealed record Finding(
    string RuleId,
    string Level,
    string Message,
    string Path,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> TargetFrameworks,
    FindingDetails? Details = null);