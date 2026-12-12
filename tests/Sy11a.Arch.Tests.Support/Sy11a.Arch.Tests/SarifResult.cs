namespace Sy11a.Arch.Tests;

public sealed record SarifResult(string RuleId, string? ArtifactPath, int Line, string Message);
