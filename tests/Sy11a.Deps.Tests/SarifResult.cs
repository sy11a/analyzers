namespace Sy11a.Deps.Tests;

/// <summary>
/// One result of a <c>check</c> report: the rule, the level, the message and the place (a repository-relative uri and the line).
/// </summary>
internal sealed record SarifResult(string RuleId, string Level, string Message, string? Uri, int? Line);
