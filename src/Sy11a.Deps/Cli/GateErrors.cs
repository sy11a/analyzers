using Sy11a.Deps.Mirror;
using Sy11a.Gate;

namespace Sy11a.Deps.Cli;

// The gate errors of the command line layer (case 0011 R-002, R-080): a
// usage error, a directory that is not a git work tree, and a workspace
// that cannot hold the report. A gate error ends the run with exit 2, as
// a report for check and host and as a stderr line for scan.
internal static class GateErrors
{
    public const string Usage = "SYV-USAGE";

    public const string NoRepository = "SYV-NOREPO";

    // A workspace that cannot hold the report: a link on the report path
    // inside the tree, a segment the walk cannot read, a directory that
    // cannot be created. The literal lives in SarifReportFile — the
    // shared flow that turns the refusal into the report — so one kind
    // of failure carries one name.
    public const string Workspace = SarifReportFile.WorkspaceProblemId;

    // A mirror source that could not be fetched or is missing, unreadable
    // or too old (R-022). The literal lives in the mirror itself, which
    // must not depend on this layer (the manifest's edge is one way,
    // `DepsCli` -> `DepsMirror`); the id has one home and one spelling.
    public const string Mirror = MirrorErrors.Mirror;

    // The platform listing that cannot be read (R-060, R-080): a
    // listing command of the dotnet that runs the tool that could not
    // start, outlived its deadline, or answered something the gate cannot
    // parse. The host comparison never runs on a platform it could not
    // read, so the run is a gate error, exit 2.
    public const string Host = "SYV-HOST";

    // The target frameworks of the head that could not be read whole
    // (R-001, R-062, plan ruling "Target frameworks without a build"):
    // a value the gate cannot resolve, an import that may decide it, a
    // targets or rsp file that mentions the property, a solution that
    // lists a project the tree does not carry, a link where a file is
    // expected, a head that will not list. The gate fails closed on
    // the repository's own declaration, so each is one gate error,
    // exit 2.
    public const string Tfm = "SYV-TFM";
}
