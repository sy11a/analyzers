namespace Sy11a.Lint.Report;

// The compiler-pin input CompilerChecks needs (the msbuild / dotnet split
// introduced by R-002 0006 step 2). Mapped from Sy11a.Gate.Workspace.BuildTool
// at the call sites Sy11a.Lint.Check / Sy11a.Lint.Cli.Profile own so the
// Report layer never references a workspace type directly (SYA0001 rules for
// 'Sy11a.Lint.Report': tool-layering - the layer may only see Gate and
// GateAffected, not GateWorkspace). Dotnet pins the compiler to the audited
// SDK; MsBuild pins it to the resolved MSBuild directory (MsBuildResolver).
internal enum CompilerAuditSource
{
    Dotnet,
    MsBuild,
}
