namespace Sy11a.Deps.Tests;

/// <summary>
/// One not-checked line of a <c>check</c> report.
/// </summary>
internal sealed record SarifNotChecked(string RuleId, string Reason);
