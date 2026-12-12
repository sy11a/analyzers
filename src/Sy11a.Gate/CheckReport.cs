namespace Sy11a.Gate;

public sealed record CheckReport(
    CheckStatus Status,
    int ExitCode,
    IReadOnlyList<RuleInfo> Rules,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<ToolProblem> Problems,
    IReadOnlyList<string> SourceLogs,
    CheckRunInfo? Run = null,
    CheckReportSections? Sections = null);