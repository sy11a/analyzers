namespace Sy11a.Arch.Cli;

// The PhaseTiming names of the sandboxed workspace load (#1369 S2b, #1368
// C8: report only, opt-in `phase:` lines). The parent's steps before the
// child (the sandbox decision, the restores, its own read of the solution's
// project files) and its cleanup are timed by SolutionLoader and
// LoadChildRunner; the child's total and its inner phases by the wiring
// (the child process, LoadChildCommand, its workspace open); the generator
// pass by LoadResultWriter, the read by LoadResultReader and the rebuild
// and its parts by SolutionRebuilder. The child's start and exit is
// load.child less load.child.main.
internal static class LoadPhases
{
    // The one sandbox decision of the load (the bwrap probe).
    public const string Sandbox = "load.sandbox";

    // The parent's listing of the working tree to pin (#1419): the git
    // listing, or the walk outside git.
    public const string PinList = "load.pin.list";

    // The parent's fingerprints of the listed files before the restores
    // (#1419).
    public const string Pin = "load.pin";

    // The parent's check of the working tree against the pin after the
    // load child and the rebuild (#1419).
    public const string PinCheck = "load.pin.check";

    // One target's sandboxed `dotnet restore`.
    public const string Restore = "load.restore";

    // The parent's own read of the project files each solution lists.
    public const string ProjectFiles = "load.projects";

    // The removal of the load child's run directory.
    public const string Cleanup = "load.cleanup";

    // bwrap plus the whole child, as the parent sees it.
    public const string Child = "load.child";

    // The child's Main from the request read to the last result written:
    // load.child less this is the process start and exit, bwrap included.
    public const string ChildMain = "load.child.main";

    // The child's MSBuildLocator registration on the pinned SDK.
    public const string ChildMSBuild = "load.child.msbuild";

    // The child's serialization of its results.
    public const string ChildWrite = "load.child.write";

    // The child's MSBuildWorkspace creation (its host services).
    public const string ChildCreate = "load.child.create";

    // The child's MSBuildWorkspace disposal (the BuildHost's shutdown).
    public const string ChildClose = "load.child.close";

    // The child's MSBuildWorkspace open (the design-time build).
    public const string ChildWorkspace = "load.child.workspace";

    // The child's compilations: the generators run here, and only here.
    public const string ChildGenerators = "load.child.generators";

    // The child's search for the projects it need not compile (part of
    // load.child.generators).
    public const string ChildGeneratorFree = "load.child.generators.free";

    // The child's MSBuild evaluation of every project and of the closure
    // beyond them, recorded for the parent's checks (concurrent with
    // load.child.generators).
    public const string ChildEvaluation = "load.child.evaluation";

    // The child's write of each project into the result (its generated
    // documents, references and recorded evaluation).
    public const string ChildRecord = "load.child.record";

    // The parent's warm-up of the rebuild, concurrent with load.child.
    public const string Warmup = "load.warmup";

    // The parent's read and validation of the result.
    public const string ResultRead = "load.result.read";

    // The parent's rebuild of the Solution from the validated result.
    public const string Rebuild = "load.rebuild";

    // The rebuild's ProjectInfos and the AdhocWorkspace Solution of them.
    public const string RebuildSolution = "load.rebuild.solution";

    // The rebuild's parse of every document (pre-parsed concurrently).
    public const string RebuildParse = "load.rebuild.parse";

    // The rebuild's compile of every project (the generator replay runs here).
    public const string RebuildCompile = "load.rebuild.compile";

    // The rebuild's check that every recorded generated document came back.
    public const string RebuildReplay = "load.rebuild.replay";
}
