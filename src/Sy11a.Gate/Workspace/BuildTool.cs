namespace Sy11a.Gate.Workspace;

// The build tool gate.json names (R-002 build.tool). `dotnet` is the .NET SDK
// dotnet build, with the BuildLogger loaded as a process-wide MSBuild logger.
// `msbuild` is Visual Studio's msbuild.exe: the BuildLogger does not load
// (it targets net11.0), so the gate runs msbuild with a gate-owned binlog
// instead and the binlog replay project (a later round) extracts the same
// evidence record. The values are the exact JSON strings gate.json carries;
// the parser turns the string into one of these values or rejects it.
public enum BuildTool
{
    Dotnet,
    MsBuild,
}