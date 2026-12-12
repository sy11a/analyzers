using System.Security.Cryptography;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// #1417: the identity of one root of the gate's run tree - the run's temp
// root the sandbox closes with a tmpfs (BuildSandbox.ClosedRoots), and the
// packages root outside the read-only $HOME - and, since #1421, of the SDK
// root and the tool directory outside it (RunTreeClosure), and, since
// #1413, of sy11a-arch's run packages folder (ToolSandboxPlan, #1369 S3), taken by
// the plan before any sandbox of it runs and compared by BuildProcess
// before every sandbox starts and after it ends.
//
// The closing tmpfs hides the run tree from the sandboxed code and makes the
// root a mount point, which the code cannot rename (EBUSY). But the code
// reaches the host file system writable through --dev-bind / / wherever no
// tmpfs or read-only bind covers it, and the PARENT of a mount point can be
// renamed (the bwrap probes of #1417): where a directory above the root is
// the user's own (a TMPDIR such as /data/tmp under a user-owned /data), the
// first build could move the whole run tree away and plant another one at
// the same spelling - its own restored packages, gate files and hard links
// to paths it can write later. The spelling checks (#1404, #1415) pass a
// real directory, and the build retry, the restore retry and every later
// graph read would bind the planted tree, the closure check and the host's
// reads would read it. The device and inode name the directory itself, not
// its spelling: a planted tree is another directory, and the comparison
// refuses it before the gate reads or binds anything of it. No process of a
// sandbox outlives it (--unshare-pid, --die-with-parent), so nothing can
// move the tree between the comparison and the next sandbox's start.
//
// The identity is read with links followed (stat), the way bwrap resolves
// a bind's source: a spelling that still leads to the pinned directory is
// the pinned directory. Every failure - a root that is missing, not a
// directory, or cannot be read - is a BuildSandboxException naming the root
// and the remedy (SY-SANDBOX, exit 2), never a pass.
//
// #1441: a pin can also hold an ABSENCE (TakeAbsent, Absent): a name that
// did not exist when the plan was made - the `.git` and the bare-repository
// HEAD of a directory git would search when it reads the repository after
// the sandbox (ToolGitDirectories) - must still not exist, read without
// following a link (ComponentLinkRead): an entry of any kind, a dangling
// link included, planted there by the sandboxed code is refused, and so is
// a name the read cannot judge. And a pin can hold a regular FILE
// (TakeFile, File): the `.git` pointer file of a linked worktree, read
// without following a link at its name, whose device, inode and content
// (ContentSha256) must stay the ones the plan read, so a pointer the code
// replaced (after moving a directory above it), swapped for a link to the
// same inode, or rewrote in place is refused too. And a
// directory pin can be read without following a link at its own name
// (TakeUnlinked, Unlinked): each level of the walk git's discovery makes
// from the repository (ToolGitDirectories), where code that renames a
// parent away and leaves a link to it in its place would keep every
// followed identity and move git's real path, and so its search.
public sealed record SandboxRootPin(string Path, string What, string Remedy, ulong Device, ulong Inode, bool Absent = false, bool File = false, bool Unlinked = false, string? ContentSha256 = null)
{
    private const string Check = "the sandbox's run-tree pin (#1417)";

    // The moments the comparison names (BuildProcess).
    public const string BeforeStart = "before the sandbox starts";

    public const string AfterExit = "after the sandbox ended";

    // The plan's pin of `path`, taken before any sandbox of the plan runs.
    // `what` names the root in the refusals, `remedy` says what the
    // operator can change.
    public static SandboxRootPin Take(string path, string what, string remedy) =>
        TakeOfKind(path, what, remedy, file: false, unlinked: false);

    // The plan's pin of the directory at `path` itself (#1441): read with
    // lstat, so a link there - now or at a comparison - is not the
    // directory it pinned.
    public static SandboxRootPin TakeUnlinked(string path, string what, string remedy) =>
        TakeOfKind(path, what, remedy, file: false, unlinked: true);

    // The plan's pin of the regular file at `path` (#1441), read with
    // lstat (a link at its name is not the file it pinned) and with the
    // SHA-256 of its content; anything but a regular file, or a read that
    // fails, is a refusal.
    public static SandboxRootPin TakeFile(string path, string what, string remedy) =>
        TakeOfKind(path, what, remedy, file: true, unlinked: true) with { ContentSha256 = ContentHash(path, what, remedy) };

    // TakeFile with the content's SHA-256 (lowercase hex) the caller
    // computed from the bytes it parsed (#1441): the pin holds the content
    // the caller judged, not a second read of the file that could differ
    // from it. The comparisons re-hash the file as for TakeFile.
    public static SandboxRootPin TakeFile(string path, string what, string remedy, string contentSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentSha256);
        return TakeOfKind(path, what, remedy, file: true, unlinked: true) with { ContentSha256 = contentSha256 };
    }

    // The one core of Take, TakeUnlinked and TakeFile: the identity read,
    // the kind the pin holds, and the refusal in that kind's words.
    private static SandboxRootPin TakeOfKind(string path, string what, string remedy, bool file, bool unlinked)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        ArgumentException.ThrowIfNullOrWhiteSpace(remedy);

        (uint Mode, ulong Device, ulong Inode)? identity = Read(path, what, remedy, unlinked);
        if (identity is { } read && SameKind(file, read.Mode))
        {
            return new SandboxRootPin(path, what, remedy, read.Device, read.Inode, File: file, Unlinked: unlinked);
        }

        string refusal = file
            ? $"{what} {path} is not a regular file the gate can pin; without its identity the gate cannot tell a file planted at that spelling from the one it read; {remedy} (decision 0009, #1441)"
            : $"{what} {path} is not a directory the gate can pin; the sandbox binds it, or the gate's run tree under it, by its spelling, and without its identity the gate cannot tell a tree planted at that spelling from the one it trusts; {remedy} (decision 0009, #1417)";
        throw new BuildSandboxException(refusal);
    }

    // The plan's pin of the absence of `path` (#1441): nothing is there
    // now, read without following a link; an entry, or a read that cannot
    // tell, is the caller's to judge before it asks, so here it is a
    // refusal.
    public static SandboxRootPin TakeAbsent(string path, string what, string remedy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        ArgumentException.ThrowIfNullOrWhiteSpace(remedy);
        RequireStillAbsent(path, what, remedy, "when the plan was made");
        return new SandboxRootPin(path, what, remedy, Device: 0, Inode: 0, Absent: true);
    }

    // Every pin of the plan still names the directory it pinned; `moment`
    // says when the comparison ran. A null or empty list (the probe, a
    // plan without a run tree) compares nothing.
    public static void RequireUnchanged(IReadOnlyList<SandboxRootPin>? pins, string moment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moment);
        if (pins is null)
        {
            return;
        }

        foreach (SandboxRootPin pin in pins)
        {
            if (pin.Absent)
            {
                RequireStillAbsent(pin.Path, pin.What, pin.Remedy, moment);
                continue;
            }

            (uint Mode, ulong Device, ulong Inode)? now = Read(pin.Path, pin.What, pin.Remedy, pin.Unlinked);
            if (now is { } read && SameKind(pin.File, read.Mode) && read.Device == pin.Device && read.Inode == pin.Inode)
            {
                RequireSameContent(pin, moment);
                continue;
            }

            // A file pin is #1441's; the directory pins are #1417's.
            (string kind, string issue) = pin.File ? ("file", "#1441") : ("directory", "#1417");
            throw new BuildSandboxException(
                $"{pin.What} {pin.Path} is no longer the {kind} the plan pinned ({moment}); sandboxed repository code moved it, or a directory above it, and planted another at that spelling, which the gate would read and bind; nothing of it is read or bound; {pin.Remedy} (decision 0009, {issue})");
        }
    }

    // A file pin's content still hashes to what the plan read (#1441). A
    // file pin without a hash (a pin built by hand rather than by TakeFile)
    // is a refusal, never a skipped comparison: the gate could not tell a
    // rewritten file from the one it read.
    private static void RequireSameContent(SandboxRootPin pin, string moment)
    {
        if (!pin.File)
        {
            return;
        }

        if (pin.ContentSha256 is not { } expected)
        {
            throw new BuildSandboxException(
                $"{pin.What} {pin.Path} is pinned as a file with no content hash ({moment}); the gate cannot tell a rewritten file from the one the plan read; nothing of it is read; {pin.Remedy} (decision 0009, #1441)");
        }

        if (string.Equals(ContentHash(pin.Path, pin.What, pin.Remedy), expected, StringComparison.Ordinal))
        {
            return;
        }

        throw new BuildSandboxException(
            $"{pin.What} {pin.Path} no longer holds what the plan read ({moment}); sandboxed repository code may have rewritten it, and the gate's later reads would follow what it names now; nothing of it is read; {pin.Remedy} (decision 0009, #1441)");
    }

    // The lowercase SHA-256 of a pinned file's content; a read that fails
    // is the refusal naming the file.
    private static string ContentHash(string path, string what, string remedy)
    {
        return SandboxReadGuard.Refusing(
            () =>
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return Convert.ToHexStringLower(SHA256.HashData(stream));
            },
            ex => $"{what} {path} cannot be read to pin its content: {ex.Message}; {remedy} (decision 0009, #1441)");
    }

    private static bool SameKind(bool file, uint mode) =>
        file ? UnixStat.IsRegular(mode) : UnixStat.IsDirectory(mode);

    // An absence pin's comparison: ComponentLinkRead answers "missing"
    // only for ENOENT; an entry of any kind, or a read it cannot make, is
    // a refusal.
    private static void RequireStillAbsent(string path, string what, string remedy, string moment)
    {
        (_, bool missing, string? unreadable) = ComponentLinkRead.Read(path);
        if (missing && unreadable is null)
        {
            return;
        }

        string found = unreadable is { } reason ? $"cannot be read ({reason})" : "exists";
        throw new BuildSandboxException(
            $"{what} {path} {found} ({moment}), where the plan needs it absent; sandboxed repository code may have planted it, and the gate's later reads would trust what it names; nothing of it is read; {remedy} (decision 0009, #1441)");
    }

    // One read (stat, or lstat for an unlinked pin); a host whose stat
    // read cannot run is the refusal it words (UnixStat's limitations),
    // never a skipped comparison.
    private static (uint Mode, ulong Device, ulong Inode)? Read(string path, string what, string remedy, bool unlinked)
    {
        if (UnixStat.HostLimitation(Check) is { } limitation)
        {
            throw new BuildSandboxException(Unreadable(path, what, remedy, limitation));
        }

        try
        {
            return unlinked ? UnixStat.TryLStatIdentity(path) : UnixStat.TryStatIdentity(path);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new BuildSandboxException(Unreadable(path, what, remedy, UnixStat.MissingExportLimitation(Check)), ex);
        }
        catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
        {
            throw new BuildSandboxException(Unreadable(path, what, remedy, UnixStat.InteropFailureLimitation(Check, ex)), ex);
        }
    }

    private static string Unreadable(string path, string what, string remedy, string limitation) =>
        $"{what} {path} cannot be pinned: {limitation}; {remedy} (decision 0009, #1417)";
}
