namespace Sy11a.Gate.Workspace;

// Per-project census row (R-030): the project name, the TFM it was built
// for, and the effective C# language version its compilation was created
// with. No path — the census file holds project names only.
public sealed record CensusProject(string Name, string TargetFramework, string LanguageVersion);
