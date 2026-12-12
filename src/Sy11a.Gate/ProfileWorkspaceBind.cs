namespace Sy11a.Gate;

// #1447: the profile workspace (`--workspace <ws>`), closed in every sandbox
// that runs repository code - the lint's restore and build
// (Sy11a.Lint.Check.BuildSandboxPlan, the graph read under the restore's
// plan included) and sy11a-arch's restore and load (ToolRestoreSandbox,
// ToolLoadSandbox). The workspace holds what the next run judges by:
// gate.json, architecture.yaml, verdicts.yaml, BannedSymbols.txt. Those
// sandboxes run over --dev-bind / /, so a workspace outside the read-only
// $HOME and the closed /tmp and /run (/srv/..., /var/lib/ci/...) was
// writable to the code they run: one run could weaken the manifest or the
// verdicts a later run on the same workspace - or the arch run after the
// lint in one pipeline - reads, a false green. Nothing inside a sandbox
// writes the workspace: the reports go there from the host process after
// the sandbox ended (WorkspaceReportWriter, WorkspaceErrorReport), and the
// run's temp root lives under TMPDIR (WorkspaceTempRoot), not under it.
//
// So the workspace is bound read-only by its real path (a read-only bind of
// a linked spelling would leave the real directory writable through
// --dev-bind / /), in the read-only stage, after the seed and the tmpfs
// mounts (BuildSandboxArguments). A workspace whose real path lies under
// the read-only $HOME or under the closed /tmp and /run (#1465) gets no bind: the sandbox never reaches it,
// or the directories above it, writable (above $HOME, since #1456, every
// folder is a mount point the sandbox cannot rename). Every workspace is pinned by its
// spelling (SandboxRootPin, the stat identity of the directory the host
// reads through that spelling): code that renames a directory above the
// workspace, or repoints a link on its spelling (which may lie outside
// $HOME while the workspace it names lies inside), and plants another
// workspace there is refused after the sandbox, before the host reads or
// writes anything of it. The pin stops only the run that made the swap,
// so what would let a run prepare one for the next is refused before
// anything is created (#1447's review, M1): a spelling that passes
// through a link (PathSpelling: a run could repoint the link), a
// workspace inside a writable root of the plan, and a workspace outside
// the read-only $HOME and the closed tmpfs under a folder the gate's
// account can write (WritableParentWalk: a run could rename that folder
// and plant another workspace at the spelling).
//
// Fail closed (BuildSandboxException, SY-SANDBOX): a workspace spelling
// that is not fully qualified, one that cannot be resolved through its
// links, one that is a file system root or not a directory, one that is
// or contains the real $HOME, one that lies inside a writable root, and
// one that is or contains a writable root of the plan (the read-only
// bind, mounted
// after the writable stage, would close that root - a TMPDIR or a
// repository inside the workspace - and without it the sandbox could
// rewrite the workspace) is refused: a workspace the gate cannot close is
// one it cannot vouch for.
internal static class ProfileWorkspaceBind
{
    // The name every refusal of the workspace opens with, its own and its
    // pin's: the report writer withholds a report that carries one
    // (WorkspaceErrorReport.WithholdsFromWorkspace).
    internal const string What = "the profile workspace";

    private const string Remedy = "keep the profile workspace in place while the gate runs, under directories the sandboxed code cannot rename (#1447)";

    private const string Reference = "(decision 0009, #1447)";

    private const string Placement = "keep the workspace under $HOME, or in a folder whose parents only root may write";

    private static ReadOnlyRootWording Wording { get; } = new(What, Tag: string.Empty, Kept: "it", Reference);

    // What `sandboxSubject` binds read-only (none when the workspace is
    // covered already) and pins (always) of the workspace; nothing for a
    // null or empty workspace (a run outside profile mode).
    // `workspace` is the workspace's full path as the host reads it,
    // `home` the plan's real $HOME (null when the plan binds none: then
    // nothing is skipped as covered by it), `writable` the plan's writable
    // roots (null or empty entries are skipped). The seam the small rows
    // drive every branch through, with no environment read.
    internal static ToolClosedPaths Close(string? workspace, string? home, IReadOnlyList<string?> writable, string sandboxSubject)
    {
        ArgumentNullException.ThrowIfNull(writable);
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxSubject);
        if (string.IsNullOrEmpty(workspace))
        {
            return ToolClosedPaths.None;
        }

        if (!Path.IsPathFullyQualified(workspace))
        {
            throw new BuildSandboxException($"{What} {workspace} is not a fully qualified path; {sandboxSubject} cannot tell which folder to keep read-only {Reference}");
        }

        (string spelled, string real) = ReadOnlyRootChecks.ResolveReal(workspace, Wording, sandboxSubject);

        // A link on the spelling lies outside the bind: a run could
        // repoint it, and the next run would pin and bind what it names.
        PathSpelling.RequireResolvesAsOwnSpelling(spelled, What, $"{sandboxSubject} binds it read-only by its real path, and the next run reads it by its spelling", "pass --workspace as the workspace's real path, reached without links (#1447)");
        if (!Directory.Exists(real))
        {
            throw new BuildSandboxException($"{What} {real} is not a directory; {sandboxSubject} cannot keep it read-only {Reference}");
        }

        RequireApartFromHomeAndWritable(real, home, writable, sandboxSubject);

        SandboxRootPin pin = SandboxRootPin.Take(spelled, What, Remedy);
        WorkspacePinRecord.Remember(pin);
        if (UnderClosedTmpfs(real, home))
        {
            return new ToolClosedPaths([], [pin]);
        }

        // Under the read-only $HOME the workspace is safe whatever the
        // folders above $HOME: since #1456 each of them is a mount point
        // in the sandbox (BuildSandboxArguments.HomeAncestorBinds), which
        // the sandboxed code cannot rename or remove, and a $HOME spelled
        // through a link it could repoint is refused at the plan
        // (SandboxHomeGuards.ResolveHome) - so no walk here.
        if (!string.IsNullOrEmpty(home) && SandboxHomeGuards.EqualsOrUnder(real, home))
        {
            return new ToolClosedPaths([], [pin]);
        }

        RequireNoWritableParent(real, sandboxSubject);
        return new ToolClosedPaths([real], [pin]);
    }

    // The workspace may neither cover the real $HOME nor lie inside or
    // contain a writable root of the plan.
    private static void RequireApartFromHomeAndWritable(string real, string? home, IReadOnlyList<string?> writable, string sandboxSubject)
    {
        // A workspace over the real $HOME would cover the writable
        // throwaways mounted inside the read-only $HOME bind
        // (ToolRestoreHome, RestoreHomeBinds) and every writable root
        // under $HOME.
        if (!string.IsNullOrEmpty(home) && SandboxHomeGuards.EqualsOrUnder(home, real))
        {
            throw new BuildSandboxException($"{What} {real} is or contains the real $HOME {home}; {sandboxSubject} cannot bind it read-only without closing what it mounts writable there {Reference}");
        }

        // Inside a writable root the sandbox can rename a folder above the
        // workspace and plant another one for the next run.
        if (!ReadOnlyRootChecks.InsideWritable(
            real,
            writable,
            root => $"{What} {real} is or contains {root}, a root {sandboxSubject} binds writable; a read-only bind would close it, and without one the sandbox could rewrite the workspace; keep the workspace apart from the repository, TMPDIR and the packages folders {Reference}"))
        {
            return;
        }

        throw new BuildSandboxException($"{What} {real} lies inside a root {sandboxSubject} binds writable; the sandbox could move a folder above the workspace and plant another one for the next run; {Placement} {Reference}");
    }

    // Outside the read-only $HOME and the closed tmpfs, a folder above the
    // workspace that the gate's account can write is one the sandboxed
    // code can rename, planting another workspace at the spelling for the
    // next run (the per-run pin stops only the run that made the swap).
    private static void RequireNoWritableParent(string real, string sandboxSubject)
    {
        string? writableParent = WritableParentWalk.FirstWritableParent(
            real,
            reason => $"{What} {real} cannot be checked for a folder above it that the gate's account can write ({reason}); {sandboxSubject} cannot vouch that no run moves it {Reference}");
        if (writableParent is null)
        {
            return;
        }

        throw new BuildSandboxException($"{What} {real} lies under {writableParent}, a folder the gate's account can write or make writable; the sandbox could move a folder above the workspace and plant another one for the next run; {Placement} {Reference}");
    }

    // Under (or equal to) /tmp or /run (#1465), or since #1473 ~/.cache,
    // ~/.ssh, ~/.gnupg or a TMPDIR under $HOME, which the sandbox closes
    // with a tmpfs of its own before any bind (BuildSandboxArguments
    // .ClosedMounts of the plan's $HOME).
    private static bool UnderClosedTmpfs(string real, string? home)
    {
        foreach (string mount in BuildSandboxArguments.ClosedMounts(home))
        {
            if (SandboxHomeGuards.EqualsOrUnder(real, mount))
            {
                return true;
            }
        }

        return false;
    }
}
