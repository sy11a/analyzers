namespace Sy11a.Gate;

// What the write of a report answered: the exit code of the run, and
// whether the SARIF file landed. The exit code alone cannot say it: an
// error report that landed and a refused write both answer with the tool
// failure (2), and a file on disk may be a stale report of an earlier run.
public sealed record ReportWriteResult(int ExitCode, bool Landed);
