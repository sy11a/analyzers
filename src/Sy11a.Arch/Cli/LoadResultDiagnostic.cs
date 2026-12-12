namespace Sy11a.Arch.Cli;

// One workspace diagnostic of the child's load (#1369 S2b). An Ok result
// carries warnings only (a Failure ends the load in the child); the
// message and the project name are display-only and neutralised.
internal sealed record LoadResultDiagnostic(LoadDiagnosticKind Kind, string Message, string? Project);
