namespace Sy11a.Lint.Check;

// One build invocation's outcome. ExitCode comes from BuildProcess
// (BuildProcessResult.ExitCode); Output is the tail of stdout/stderr (the
// BuildClassifier uses it for SY-BUILD when the logger emitted no error
// diagnostics); BinlogPath is the gate-owned binlog the msbuild run
// wrote, when the run used BuildTool.MsBuild (BuildRunner allocates a
// fresh per-run binlog and leaves it under runDir so MsbuildEvidence
// can replay it). Dotnet runs leave BinlogPath null. The pipeline owns
// the lifecycle of the binlog file: the replay reads it, the runDir is
// wiped by the caller (WorkspaceTempRoot.Delete or CheckCommand's
// DeleteTempRoot) and that takes the binlog with it. The gate's
// fail-closed posture is that no runDir ever survives, so the binlog
// never lingers.
internal sealed record BuildResult(int ExitCode, string Output, string? BinlogPath = null)
{
    public bool Succeeded => ExitCode is 0;
}