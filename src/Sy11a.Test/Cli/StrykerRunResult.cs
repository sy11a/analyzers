namespace Sy11a.Test.Cli;

// The outcome of one Stryker invocation (case 0002 M4, T42). ExitCode is the
// Stryker process exit code when the run finished on its own; it is the
// sentinel -1 after a hard kill (StrykerRunner never reads ExitCode when the
// bounded wait may not have settled). Output is the captured stdout and
// stderr, kept in full so the failure message can carry the tail. HardKilled
// is true when the per-run time bound elapsed and StrykerRunner killed the
// process tree; the mutate pipeline reads HardKilled before the exit code
// and maps it to exit 2 with a "Stryker did not finish within <bound>"
// message (R-090: the hang guard is a tool-failure path distinct from
// "Stryker exited non-zero").
internal sealed record StrykerRunResult(int ExitCode, string Output, bool HardKilled = false);
