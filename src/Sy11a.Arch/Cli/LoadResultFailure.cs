namespace Sy11a.Arch.Cli;

// Why the child's load failed (#1369 S2b). RuleId must be SY-LOAD or
// SY-SANDBOX (the in-child SDK pin refusal); the reason is neutralised
// before it reaches a report.
internal sealed record LoadResultFailure(string Reason, string RuleId);
