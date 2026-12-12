namespace Sy11a.Test.Cli;

// One MTP run's outcome. HardKilled is true when the tool killed the process tree
// 60 s after the tier limit; ExitCode then reflects the killed process and is not
// meaningful, so the outcome mapper checks HardKilled before the exit code. A
// process that could not be started is reported as ExitCode -1 (real MTP exit
// codes are >= 0) and maps to SYT-RUN.
internal sealed record TestRunResult(int ExitCode, bool HardKilled, string Output);
