using System.Globalization;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// The security check on the sandbox's extra read-only binds (decision 0009
// residual, HIGH finding): SandboxReadOnlyBinds — the NuGet chain resolved by
// NuGetConfigBinds plus the walked-up AncestorBuildFiles — comes partly from
// repository-controlled NuGet.config files. A repository can name a host
// directory under /tmp or /run (for example /tmp/tmux-1000,
// /tmp/.X11-unix, /run/user/1000/systemd or /run/docker.sock's folder) as a
// "local feed"; the read-only bind then brings host Unix sockets back into the
// sandbox. `connect()` works on a read-only mount, so the build can ask a host
// process to write for it, and the closed tmpfs side channel (decision 0009:
// --unshare-ipc, closed /tmp and, since #1465, all of /run) is open again. A symlink as the bind source is resolved
// by bwrap on the host, so it can point at such a directory too.
//
// Validate applies three rules, in order, and returns the kept candidates in
// order:
//   1. A candidate (made absolute with Path.GetFullPath) that does not lie
//      strictly below one of BuildSandboxArguments.ClosedMounts ("/tmp/...",
//      "/run/...", and since #1473 "~/.cache/...", "~/.ssh/...",
//      "~/.gnupg/..." and a TMPDIR under $HOME; ordinal, starts with
//      mount + "/") is dropped. Such a
//      path is visible in the sandbox anyway — only paths the closed tmpfs
//      mounts hide need a bind back — and binding it again only adds risk.
//   2. A kept candidate must be a plausible NuGet input. The chain comes
//      from repository-controlled NuGet.config files, so a repository could
//      name ANY path under /tmp or /run as a "local feed" — including
//      host credentials the closed tmpfs was meant to hide (for example
//      auth.json under /run/user/<uid>/containers, or the file
//      /tmp/krb5cc_<uid>) — and the read-only bind would hand them to the
//      sandboxed build. Nothing under /run is refused (#1465; under
//      /run/user: "is under /run/user, which holds per-user runtime state,
//      not NuGet input", elsewhere under /run: "is under /run, which holds
//      the host's runtime state ..., not NuGet input": no NuGet feed,
//      config or build file belongs there); under /tmp a
//      directory is kept (a local feed or fallback folder) and a regular
//      file only when its name is one of the walked-up build input names
//      (AncestorBuildFiles.Names, ordinal); any other existing entry is
//      refused ("is not a NuGet feed directory or a known build or NuGet
//      config file"), and a path that does not exist is dropped (a missing
//      feed binds nothing). Every refusal is the BuildSandboxException
//      described below (SY-SANDBOX, fail closed).
//   3. A kept candidate is refused with BuildSandboxException (the caller
//      maps that to the SY-SANDBOX exit-2 condition, fail closed) when
//        - any component from the first one below the mount down to the
//          candidate itself is a link ("is or passes through a link"): bwrap
//          resolves the bind source on the host, so a link anywhere along
//          the way would bind bytes the gate never checked;
//        - the type walk (the trusted /usr/bin/find, lstat only, without -L,
//          so links are never followed) meets a Unix socket, FIFO, block or
//          character device at the candidate or anywhere below it ("contains
//          a host Unix socket, FIFO or device"): the walk reads the live
//          tree, so a socket the host moved after its bind, a socket path
//          containing a space, and a FIFO (a host channel just like a
//          socket) are all seen where a host socket table would miss them,
//          and the bind would give the sandboxed build connect()/open()
//          access to the host peer;
//        - the type walk cannot be run (a start or output-pipe failure) or
//          exits nonzero ("cannot be inspected"): a path that cannot be
//          inspected cannot be proven safe, so the bind is refused (fail
//          closed).
//
// Residual: the bind is live, so a socket or FIFO a HOST process creates in
// a re-bound directory after validation becomes visible inside the sandbox;
// repository code cannot do this (it runs only inside the sandbox, where the
// path is read-only). Abstract sockets were already a residual of decision
// 0009.
internal static class SandboxBindValidator
{
    // The subject the refusal messages name: the tmpfs re-binds above, and
    // the restore sandbox's $HOME paths (#962) below. The message shape
    // ("<subject> <path> <reason>") is the pinned contract; only the
    // subject differs between the callers. The writable-root subject is
    // the one the plan's own refusals (RestoreHomeBinds.PrepareWritableRoot)
    // name too, so the two layers cannot drift apart. The M-2 read-only
    // subject below is the one exception: it is built from the sandbox the
    // refusal speaks for (#1070), because since #1023 the build plan runs
    // the same walk over its own read-only list.
    private const string ReadOnlySubject = "sandbox read-only path";
    private const string RestoreHomeSubject = "the restore sandbox's $HOME path";
    internal const string RestoreWritableSubject = "the restore sandbox's writable root under $HOME";

    public static IReadOnlyList<string> Validate(IReadOnlyList<string> candidates)
        => Validate(candidates, HomeCredentialDirectories.HomeFromEnvironment());

    // The credential-directory refusal (#491, HomeCredentialDirectories)
    // runs first for every candidate, before the tmpfs-mount test drops the
    // paths outside the mounts: a feed under $HOME is dropped by rule 1, so
    // the refusal must see it before that. `home` null skips it.
    internal static IReadOnlyList<string> Validate(IReadOnlyList<string> candidates, string? home)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        IReadOnlyList<string> mounts = BuildSandboxArguments.ClosedMounts(home);
        List<string> kept = [];
        foreach (string candidate in candidates)
        {
            HomeCredentialDirectories.RequireNone(candidate, home);
            // TrimEndingDirectorySeparator: "/tmp/" survives GetFullPath and would count as strictly below "/tmp", walking the whole of /tmp.
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            string? mount = StrictMountOf(full, mounts);
            if (mount is null)
            {
                continue;
            }

            if (!CheckPlausibleInput(full, mount))
            {
                continue;
            }

            RequireNotCoveringTempDirectory(full);
            CheckLinkFree(full, mount, ReadOnlySubject);
            CheckNoSpecialFiles(full, ReadOnlySubject);
            CheckOwnership(full, mount, ReadOnlySubject);
            kept.Add(full);
        }

        return kept;
    }

    // The checks of a bind the gate itself composed (the profile-mode policy
    // binds, #550): no plausibility rule - a tool-created inject file has no
    // build-input name - but the same link, special-file and ownership
    // checks for what lies strictly below a tmpfs mount. A path outside the
    // mounts is visible in the sandbox anyway, and a path that does not
    // exist is left to BuildSandboxArguments, which fails closed on a
    // missing read-only root.
    internal static void ValidateToolCreated(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        IReadOnlyList<string> mounts = BuildSandboxArguments.ClosedMounts(HomeCredentialDirectories.HomeFromEnvironment());
        foreach (string path in paths)
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            string? mount = StrictMountOf(full, mounts);
            if (mount is null || !Path.Exists(full))
            {
                continue;
            }

            CheckLinkFree(full, mount, ReadOnlySubject);
            CheckNoSpecialFiles(full, ReadOnlySubject);
            CheckOwnership(full, mount, ReadOnlySubject);
        }
    }

    // Rule 4 (#486, #550): every component from the first one below the
    // mount down to the candidate - the directories on the path and the
    // feed or file itself - must be the gate's user's or root's and not
    // writable by anyone else (TmpEntryOwnership). The mount itself is
    // judged first by its own rule (root's, sticky when others can write,
    // TmpEntryOwnership.MountRefusal, #1220), not walked as an entry. A
    // planted build file or feed, or a directory a second account can
    // rename under the check, is the SY-SANDBOX refusal.
    private static void CheckOwnership(string candidate, string mount, string subject)
    {
        if (TmpEntryOwnership.MountRefusal(mount) is { } mountReason)
        {
            throw new BuildSandboxException($"{subject} {candidate} (the mount {mount}) {mountReason}");
        }

        string current = mount;
        foreach (string component in candidate[mount.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (TmpEntryOwnership.Refusal(current) is { } reason)
            {
                string where = string.Equals(current, candidate, StringComparison.Ordinal) ? string.Empty : $" (the directory {current})";
                throw new BuildSandboxException($"{subject} {candidate}{where} {reason}");
            }
        }

        CheckContentsOwnership(candidate, subject);
    }

    // The same ownership rule for what a bound directory holds (#1220,
    // the PR #1179 review): the component walk stops at the feed, so a
    // subdirectory another account owns or may write to (an archive
    // extracted with its modes, a umask-000 lapse) would let that account
    // plant a package the sandboxed restore reads. The trusted find walks
    // everything below the candidate with lstat (no -L) and prints the
    // first entry that another account (neither the user nor root) owns,
    // that every account may write to, or that its group may write to
    // when the group is not the user's own private group. A link's own
    // mode bits mean nothing (always 0777), so only its owner is judged.
    // A file candidate has nothing below it. A find that cannot run,
    // whose output cannot be read or that exits nonzero is the fail-closed
    // "cannot be inspected".
    private static void CheckContentsOwnership(string candidate, string subject)
    {
        if (TrustedFind.ContentsOwnershipRefusal(candidate, $"{subject} {candidate}") is not { } refusal)
        {
            return;
        }

        throw refusal.Failure is { } failure
            ? new BuildSandboxException(refusal.Message, failure)
            : new BuildSandboxException(refusal.Message);
    }

    // The component link walk for one of the restore sandbox's three
    // $HOME paths (decision 0009 as amended 2026-10-28, #962 -
    // RestoreHomeBinds calls this before it creates or seeds anything):
    // the components below $HOME down to the path itself must be
    // link-free, because bwrap resolves a bind's destination on the host
    // and a link there (a linked ~/.nuget, a linked ~/.local) would land
    // the throwaway mount outside $HOME, over state the gate never
    // chose. The walk is cheap (one component at a time) and
    // load-bearing, so it covers the whole path below $HOME. The
    // find-based type walk is NOT here anymore (#962, the Opus final
    // round): it used to scan the whole real tree under the path, and a
    // big ~/.nuget/packages or a stray socket in it refused runs whose
    // seed never reads it - the seed copies only the decision-named
    // state, so the type walk scans exactly those seed sources instead
    // (ValidateHomeSeedSources below, fed by RestoreHomeBinds.SeedSources).
    internal static void ValidateHomeThrowawayPath(string candidate, string home)
        => CheckLinkFree(candidate, home, RestoreHomeSubject);

    // The seed-scoped type walk (#962, the Opus final round): the same
    // rules 3b/3c of Validate - no Unix socket, FIFO or device, and a
    // find that cannot run or exits nonzero is the fail-closed "cannot
    // be inspected" - but run over the DECISION-NAMED seed sources of
    // one non-warm $HOME path (the first-use sentinels, NuGet/NuGet.Config,
    // the Migrations marker tree - never the HTTP cache, decision 0009,
    // #1065), the entries the seed
    // may copy into the writable layer the restore sees, not the whole
    // real tree under the path. A source that does not exist walks
    // nothing (the caller seeds nothing from it); a source that exists
    // as anything else - a FIFO named NuGet.Config, a sentinel-named
    // socket - is refused like before, fail closed with the source
    // named.
    internal static void ValidateHomeSeedSources(IReadOnlyList<string> seedSources)
    {
        ArgumentNullException.ThrowIfNull(seedSources);

        foreach (string source in seedSources)
        {
            if (Directory.Exists(source) || File.Exists(source))
            {
                CheckNoSpecialFiles(source, RestoreHomeSubject);
            }
        }
    }

    // The same component walk for a WARM $HOME path - one that gets NO
    // throwaway (M-2, #962 review): a ro-bind does not follow symlinks,
    // so a warm path that IS a link, or reaches its real state through
    // one (a warm ~/.nuget -> /big-disk/.nuget), would pass the presence
    // test and leave the restore writing at the link's target through
    // the --dev-bind / / - outside every protection, persisting across
    // runs. Fail closed (SY-SANDBOX) like every refused bind; the type
    // walk does not apply - nothing is copied from a warm path and the
    // gate opens nothing in it.
    internal static void ValidateHomeWarmPath(string candidate, string home)
        => CheckLinkFree(candidate, home, RestoreHomeSubject);

    // The same component walk for a read-only DESTINATION of a plan's list
    // that lies under $HOME (M-2, #962 review - BuildSandboxPlan): the same
    // link-out channel the warm paths close, for the plan's own read-only
    // roots under $HOME (the packages root of the default layout, an SDK
    // installed under ~/.dotnet, a NuGet chain entry). The subject names the
    // SANDBOX the refusal speaks for - the restore's or the build's, since
    // #1023 the build plan runs the same walk over its own list (#1070).
    internal static void ValidateHomeReadOnlyPath(string candidate, string home, string sandboxSubject) =>
        CheckLinkFree(candidate, home, HomeReadOnlySubject(sandboxSubject));

    // The M-2 refusal's subject: the sandbox whose read-only list carries
    // the destination under $HOME. The wording is the one shape both plans
    // share - the restore's ("the restore sandbox") is byte-identical to
    // the one it always had, and the build's names the build sandbox.
    private static string HomeReadOnlySubject(string sandboxSubject) =>
        $"{sandboxSubject}'s read-only path under $HOME";

    // The same component walk for one of the restore plan's WRITABLE
    // roots under $HOME (#962/#1033 - the ONE configured root that may
    // sit under $HOME, the packages root; TMPDIR is no candidate since
    // R1): the writable bind mounts at
    // the path's own spelling nested inside the read-only $HOME, and a
    // link on any component below $HOME down to the root would leave
    // the restore writing at the link's target through the --dev-bind
    // / / - over state the gate never chose, persisting across runs.
    internal static void ValidateHomeWritableRoot(string candidate, string home)
        => CheckLinkFree(candidate, home, RestoreWritableSubject);

    // Whether the ENTRY ITSELF of a writable root under $HOME is a Unix
    // socket, FIFO or device (#962/#1033): the trusted /usr/bin/find
    // lists the candidate with lstat only (no -L, so a link is a link
    // and is never followed - CheckLinkFree has already refused those)
    // and -maxdepth 0, so nothing below the root is visited and the big
    // working-cache trees (a populated packages folder, a busy
    // working-cache root with a test platform's socket in a sibling
    // directory) refuse no
    // run - only the entry the bind would mount on can. .NET's own
    // File.Exists/Directory.Exists cannot see a socket or FIFO at all,
    // which is why the classification is find's and not theirs. A find
    // that cannot be started or whose output cannot be read is the
    // fail-closed "cannot be inspected" exception; a NONZERO exit is
    // find's own missing-path answer and reads false - the caller
    // creates the empty mount point there, and every other cause of a
    // nonzero exit (a parent find cannot stat) makes that create fail
    // closed itself, so nothing uninspectable is ever bound.
    internal static bool HomeWritableRootEntryIsSpecial(string candidate)
    {
        (string stdout, _, int exitCode, Exception? drainFailure) = TrustedFind.Run(
            [candidate, "-maxdepth", "0", "(", "-type", "s", "-o", "-type", "p", "-o", "-type", "b", "-o", "-type", "c", ")", "-print", "-quit"],
            $"{RestoreWritableSubject} {candidate} cannot be inspected: find could not be started: ");
        if (drainFailure is not null)
        {
            throw new BuildSandboxException($"{RestoreWritableSubject} {candidate} cannot be inspected: {drainFailure.Message}", drainFailure);
        }

        return exitCode is 0 && stdout.Trim().Length is not 0;
    }

    // The seed copy's find (M-4, #962 review - RestoreHomeBinds calls
    // this): the same trusted /usr/bin/find, arguments through
    // ArgumentList so a path is never re-parsed by a shell, stdout read
    // as NUL-separated entries (a path with a newline can never be
    // split). The callers use it as the only no-open classification of
    // what the seed may copy: .NET's own attributes cannot tell a FIFO
    // or a device from a regular file (both report FileAttributes.Normal
    // on Unix), and opening the entry to find out is exactly what must
    // never happen - CopyTo on a FIFO blocks the gate on the host peer
    // and on /dev/zero fills the run directory. A find that cannot be
    // started, whose output cannot be read, or that exits nonzero is the
    // fail-closed BuildSandboxException: a tree that cannot be inspected
    // cannot be proven to hold only the entries the copy may open.
    internal static string[] FindZeroSeparated(IReadOnlyList<string> arguments)
    {
        (string stdout, string stderr, int exitCode, Exception? drainFailure) = TrustedFind.Run(arguments, "the seed copy's find could not be started: ");
        if (drainFailure is not null)
        {
            throw new BuildSandboxException("the seed copy's find output could not be read: " + drainFailure.Message, drainFailure);
        }

        if (exitCode is not 0)
        {
            throw new BuildSandboxException(
                $"the seed copy's find exited {exitCode.ToString(CultureInfo.InvariantCulture)}: {stderr.Trim()}");
        }

        List<string> entries = [];
        foreach (string entry in stdout.Split('\0'))
        {
            if (entry.Length is not 0)
            {
                entries.Add(entry);
            }
        }

        return [.. entries];
    }

    // The tmpfs mount the candidate lies strictly below (starts with
    // mount + "/", ordinal), or null: equal to the mount is not "below" —
    // the mount point itself is the tmpfs root the sandbox replaces.
    // `mounts` is BuildSandboxArguments.ClosedMounts of the run's $HOME
    // (#1473: ~/.cache, ~/.ssh, ~/.gnupg and a TMPDIR under $HOME beside
    // /tmp and /run), so a feed or build file under ~/.cache passes the
    // same rules as one under /tmp.
    private static string? StrictMountOf(string candidate, IReadOnlyList<string> mounts)
    {
        foreach (string mount in mounts)
        {
            if (candidate.StartsWith(mount + "/", StringComparison.Ordinal))
            {
                return mount;
            }
        }

        return null;
    }

    // The plausibility rule (rule 2 in the header) for one kept candidate:
    // the bind list comes from repository-controlled NuGet.config files, so
    // without it a repository could re-bind any /tmp or /run path and
    // read host credentials the closed tmpfs hides (rule 2's reason above).
    // Under /run nothing is plausible (#1465; before it the closed tmpfs
    // covered /run/user alone) — refused, fail closed, the same
    // BuildSandboxException the BuildSandboxException-mapping caller turns
    // into SY-SANDBOX; a candidate under /run/user keeps its own wording.
    // Under /tmp (and since #1473 under every home mount of ClosedMounts)
    // a directory is a local feed or fallback folder and is kept; a regular file is kept only when its name is one
    // of AncestorBuildFiles.Names (ordinal — the names the walk-up itself
    // probes, so the re-bind is exactly what the walk could have asked for);
    // any other existing entry is refused. A path that neither File.Exists
    // nor Directory.Exists sees is not kept: a missing feed binds nothing,
    // and the caller drops it. Returns true when the candidate is kept,
    // false when the caller must drop it.
    private static bool CheckPlausibleInput(string full, string mount)
    {
        if (string.Equals(mount, BuildSandboxArguments.RunMount, StringComparison.Ordinal))
        {
            // #1465: the closed tmpfs covers all of /run now; the /run/user
            // wording stays as it was for a candidate under it.
            if (full.StartsWith(BuildSandboxArguments.RunUserMount + "/", StringComparison.Ordinal))
            {
                throw new BuildSandboxException(
                    $"sandbox read-only path {full} is under /run/user, which holds per-user runtime state, not NuGet input");
            }

            throw new BuildSandboxException(
                $"sandbox read-only path {full} is under /run, which holds the host's runtime state (Docker, libvirt, system D-Bus sockets), not NuGet input (decision 0009, #1465)");
        }

        bool isDirectory = Directory.Exists(full);
        if (!isDirectory && !File.Exists(full))
        {
            return false;
        }

        if (isDirectory)
        {
            return true;
        }

        string name = Path.GetFileName(full);
        foreach (string known in AncestorBuildFiles.Names)
        {
            if (string.Equals(name, known, StringComparison.Ordinal))
            {
                return true;
            }
        }

        throw new BuildSandboxException(
            $"sandbox read-only path {full} is not a NuGet feed directory or a known build or NuGet config file");
    }

    // #1473 (PR #1484 review minor 1): a kept candidate that is the gate's
    // TMPDIR or contains it - by its spelling or its real path, against
    // TMPDIR's spelling and its real path - is refused, fail closed, like a
    // candidate under /run: its read-only bind back would show the host's
    // TMPDIR inside the sandbox, whose tmpfs (/tmp, ~/.cache or the closed
    // TMPDIR under $HOME, SandboxHomeTmpfs) closes the .NET diagnostics
    // sockets and debugger FIFOs the host's builds keep there and every
    // sibling run tree; a socket created there after this check would be
    // reachable through the bind. Before #1473 such a candidate under
    // ~/.cache (local-ci's ~/.cache/sy11a-ci) was not under a closed mount
    // and was dropped; refused now, so a NuGet.config naming it fails with
    // the reason instead of a restore that misses the feed. A feed under
    // TMPDIR (a test's or a run's own folder) contains no TMPDIR and stays.
    private static void RequireNotCoveringTempDirectory(string full)
    {
        IReadOnlyList<string> temps = BuildSandboxArguments.SpelledAndReal(Path.GetTempPath());
        IReadOnlyList<string> spellings = BuildSandboxArguments.SpelledAndReal(full);
        if (!temps.Any(temp => spellings.Any(spelling => PathHelper.EqualsOrUnder(temp, spelling, StringComparison.Ordinal))))
        {
            return;
        }

        throw new BuildSandboxException(
            $"sandbox read-only path {full} is or contains the gate's TMPDIR ({temps[^1]}), which the sandbox closes with a tmpfs; binding it back would reopen the .NET diagnostics sockets and FIFOs the host's builds keep there and the other runs' trees; name a feed folder that does not contain TMPDIR (decision 0009, #1473)");
    }

    // The link walk for one kept candidate: every component from the first
    // one below the mount down to the candidate itself must not be a link
    // (LinkTarget is not null). A link check failure is the fail-closed
    // "cannot be inspected" — the same BuildSandboxException the
    // BuildSandboxException-mapping caller turns into SY-SANDBOX.
    private static void CheckLinkFree(string candidate, string mount, string subject)
    {
        string[] components = candidate[mount.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = mount;
        try
        {
            foreach (string component in components)
            {
                current = Path.Combine(current, component);
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.LinkTarget is not null)
                {
                    throw new BuildSandboxException($"{subject} {candidate} is or passes through a link");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException($"{subject} {candidate} cannot be inspected: {ex.Message}", ex);
        }
    }

    // The type walk for one kept candidate: the trusted /usr/bin/find (an
    // absolute path, arguments through ArgumentList so a candidate path is
    // never re-parsed by a shell) lists the candidate itself and every entry
    // below it with lstat (no -L, so a link is never followed —
    // CheckLinkFree has already refused those) and stops at the first Unix
    // socket, FIFO, block or character device it meets. find reads the live
    // tree, so the check does not depend on a host table a socket rename
    // leaves stale, and no field split can break on a path containing a
    // space; a FIFO counts like a socket because open() through a read-only
    // mount reaches the host pipe just as connect() reaches a socket's peer.
    //
    // Validate stays synchronous, so the run (the shared TrustedFind.Run)
    // is joined without waiting on a task anywhere: the drain starts
    // find's stderr read with ReadToEndAsync synchronously — before the
    // stdout read, so neither pipe can fill and block find — awaits it
    // in its own context and copies the text out, and the only join is
    // a ManualResetEventSlim Wait after WaitForExit, when find's pipes
    // are closed. Non-empty stdout is the "contains a host Unix socket,
    // FIFO or device" refusal; a find that cannot be started, whose
    // output cannot be read, or that exits nonzero is the fail-closed
    // "cannot be inspected" — the same BuildSandboxException the
    // BuildSandboxException-mapping caller turns into SY-SANDBOX.
    private static void CheckNoSpecialFiles(string candidate, string subject)
    {
        string[] arguments = [candidate, "(", "-type", "s", "-o", "-type", "p", "-o", "-type", "b", "-o", "-type", "c", ")", "-print", "-quit"];
        (string stdout, string stderr, int exitCode, Exception? drainFailure) = TrustedFind.Run(
            arguments,
            $"{subject} {candidate} cannot be inspected: find could not be started: ");
        if (drainFailure is null && stdout.Trim().Length is 0 && exitCode is 0)
        {
            return;
        }

        throw BuildRefusal(candidate, subject, stdout, exitCode, stderr, drainFailure);
    }

    // The BuildSandboxException for a failed type walk, in precedence order:
    // a drain that failed (or a find that could not start, thrown by the
    // shared run before this) is "cannot be inspected" with the exception as
    // the inner one;
    // non-empty stdout means find met a Unix socket, FIFO, block or
    // character device and its -print -quit line names it; a nonzero exit
    // with no match is the fail-closed "cannot be inspected" carrying find's
    // stderr tail.
    private static BuildSandboxException BuildRefusal(string candidate, string subject, string stdout, int exitCode, string stderr, Exception? drainFailure)
    {
        if (drainFailure is not null)
        {
            return new BuildSandboxException($"{subject} {candidate} cannot be inspected: {drainFailure.Message}", drainFailure);
        }

        string trimmedOutput = stdout.Trim();
        if (trimmedOutput.Length is not 0)
        {
            return new BuildSandboxException(
                $"{subject} {candidate} contains a host Unix socket, FIFO or device: {UntrustedSpellingNote.Neutralise(trimmedOutput.Split('\n', 2)[0].Trim())}");
        }

        return new BuildSandboxException(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{subject} {candidate} cannot be inspected: find exited {exitCode}: {UntrustedSpellingNote.Neutralise(stderr.Trim())}"));
    }
}
