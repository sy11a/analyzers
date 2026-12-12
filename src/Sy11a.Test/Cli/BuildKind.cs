namespace Sy11a.Test.Cli;

// How one `dotnet build` of the evidence round compiles (#1184). Evidence is
// the original: --no-incremental, so Csc runs for every project the target
// builds and the build logger records its inputs. Incremental is a normal
// build: an up-to-date project skips Csc and leaves no Csc record. ForcedRebuild
// is the targeted second step of the affected mode: it re-runs Csc for the one
// project the target names (-t:Rebuild, references are not built again).
internal enum BuildKind
{
    Evidence,
    Incremental,
    ForcedRebuild,
}
