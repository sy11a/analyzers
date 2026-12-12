namespace Sy11a.Catalog.Cli;

internal sealed record CompiledProject(
    string ProjectName,
    string TargetFramework,
    string SarifPath,
    string? ProjectPath);