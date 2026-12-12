namespace Sy11a.Lint.Tests;

internal sealed record Diag(
    string RuleId,
    string? Level,
    string File,
    int Line = 1,
    int Column = 1,
    string Message = "msg",
    bool Suppressed = false,
    bool NoLocation = false,
    IReadOnlyList<DiagSuppression>? Suppressions = null);
