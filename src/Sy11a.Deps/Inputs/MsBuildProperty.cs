namespace Sy11a.Deps.Inputs;

// One property definition of a project or props file (case 0011 R-001):
// the raw value as written, the file and the line it is written at, the
// element's place in the file's evaluation order, and whether it is
// conditioned — a `Condition` of its own, one on the `PropertyGroup`
// around it, or a `Choose` selecting the group. Only a definition MSBuild
// evaluates is collected, and the conditioned ones are collected too: the
// resolver refuses those by name instead of silently dropping them.
internal sealed record MsBuildProperty(
    string Name,
    string Value,
    string Path,
    int Line,
    bool Conditioned,
    int Order);
