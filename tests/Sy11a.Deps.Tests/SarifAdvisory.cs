namespace Sy11a.Deps.Tests;

/// <summary>
/// One advisory signal of a <c>check</c> report: it lists and does not gate.
/// </summary>
internal sealed record SarifAdvisory(string Kind, string? Path, int? Line, string Message);
