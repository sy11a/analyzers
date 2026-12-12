namespace Sy11a.Gate;

// Every BuildErrorEventArgs / BuildWarningEventArgs as it was raised, with the project
// context it belongs to - or nulls/empties when the diagnostic has no project context
// (raised outside any recorded project context). TaskName is the task whose
// BuildEventContext raised it, empty when none; the SARIF cross-check compares only
// diagnostics TaskName Csc, so an unattributed event stays empty in the record.
// Configuration is the configuration of the context that raised the diagnostic
// (operator ruling 2026-10-16: other-configuration builds are listed, not
// gated). It is empty when no context applies, and is consulted by the SARIF
// cross-check to drop a diagnostic that does not belong to the outer
// configuration, which would otherwise leak into the comparison.
public sealed record BuildEvidenceDiagnostic(
    string Severity,
    string Code,
    string File,
    int Line,
    int Column,
    string Message,
    string Subcategory,
    string? ProjectPath,
    string? TargetFramework,
    string TaskName = "",
    string Configuration = "");
