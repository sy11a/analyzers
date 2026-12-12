namespace Sy11a.Gate;

// #1369 S3: the packages of one sy11a-arch load (since #1369 S4-1b also
// of one sy11a-test run, whose restore and build read them). `RunFolder` is a per-run
// folder (ToolSandboxPlan.CreateRunDirectory, 0700 under the resolved
// TMPDIR) that NUGET_PACKAGES names: the restore sandbox binds it writable,
// the load sandbox read-only, and the caller deletes it after the load, so
// nothing a restore writes there reaches another run or another repository.
// `HostRoot` is the host's effective packages root (HostPackagesRoot, by
// its real path) that NUGET_FALLBACK_PACKAGES names: both sandboxes bind it
// read-only (ToolHostPackagesRoot), so warm packages are used in place and
// a miss downloads into the run folder. This replaces the gate-owned,
// persistent folder shared by every repository (the cross-run plant).
//
// `Sandboxes` is how the refusals of the host root and of the run's temp
// folders name the tool's sandboxes (#1519): the arch's "the restore and
// load sandboxes" when not given, so its texts stay as they were;
// sy11a-test passes its own words.
public sealed record ToolPackages(string RunFolder, string HostRoot)
{
    // The arch's words for its sandboxes, the default of every refusal
    // that names the tool's sandboxes (#1519).
    public const string ArchSandboxes = "the restore and load sandboxes";

    private const string ArchRunFolderPrefix = "sy11a-arch-packages-";

    public string Sandboxes { get; init; } = ArchSandboxes;

    // The packages of a sandboxed load: the host root as resolved
    // (`hostRoot`, null when HostPackagesRoot gave none) judged and turned
    // into its real path first, then the run folder created. Every refusal
    // is a BuildSandboxException (SY-SANDBOX), and a refused host root
    // creates nothing. `runFolderPrefix` names the run folder by its tool
    // (#1369 S4-1a), so a stale folder says whose it is; the arch's
    // `sy11a-arch-packages-` when not given. `sandboxes` names the tool's
    // sandboxes in the refusals (#1519), the arch's words when not given.
    // One method with defaults and not an overload, so a cref to ForRun
    // stays unambiguous.
    public static ToolPackages ForRun(string? hostRoot, string runFolderPrefix = ArchRunFolderPrefix, string sandboxes = ArchSandboxes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxes);
        string real = ToolHostPackagesRoot.RealRoot(hostRoot, sandboxes);
        DirectoryInfo runFolder = ToolSandboxPlan.CreateRunDirectory(runFolderPrefix, "the run's packages folder", "; the restore sandbox has nowhere private to restore into", sandboxes);
        return new ToolPackages(runFolder.FullName, real) { Sandboxes = sandboxes };
    }
}
