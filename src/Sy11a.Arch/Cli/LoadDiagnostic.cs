namespace Sy11a.Arch.Cli;

// Project: the name of the project a per-project workspace diagnostic
// (Roslyn's ProjectDiagnostic) belongs to (#1355); null when the diagnostic
// names no project or the project is not in the loaded solution.
internal sealed record LoadDiagnostic(LoadDiagnosticKind Kind, string Message, string? Project = null);
