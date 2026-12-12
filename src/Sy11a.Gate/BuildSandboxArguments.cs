using System.Globalization;

namespace Sy11a.Gate;

// The bwrap argument sequence for the gate's build sandbox (decision 0009).
// The shape is the one the decision sets: closed side channels first
// (--unshare-pid, --unshare-ipc, since #1437 --unshare-net - or, for a
// restore since #1438 part b, the user namespace that maps the host user
// back inside pasta's network namespace, see NetworkNamespace below -
// --new-session, --die-with-parent), the host file system as the seed (--dev-bind / /),
// since #1456 every folder above the real $HOME mounted on itself, top-down
// (HomeAncestorBinds: a mount point cannot be renamed away, and a tmpfs
// after them keeps what it closes closed), since #1506 the gate stores
// outside $HOME and the folders above them likewise (GateStoreAncestorBinds;
// inside a writable root, GateStoreWritableRootBinds after the writable
// binds), since #1474 a fresh tmpfs over
// /dev/shm and a fresh mqueue over /dev/mqueue (DeviceIpcTmpfs: the host's
// POSIX shared memory and message queues stayed reachable through the
// seed; after the ancestor binds, so a $HOME under /dev cannot bind the
// host's /dev/shm back over it), then --proc /proc, the closed
// tmpfs over /tmp and, since #1465, all of /run (the
// compiler-server and MSBuild-node pipes and the D-Bus session bus are all
// reachable there, and under /run the Docker and libvirt sockets, the
// system D-Bus and systemd-resolved's socket, a DNS channel out of a
// sandbox with no network; before #1465 only /run/user was closed - see
// ClosedRunTmpfs), then the read-only $HOME (RestoreHomeBind, below), since
// #1473 a tmpfs over ~/.cache, ~/.ssh and ~/.gnupg (HomeTmpfs: the
// read-only bind stops writes, not connect() to a socket or open() of a
// FIFO - the .NET diagnostics sockets of the host's builds in a TMPDIR
// under ~/.cache, the ssh and gpg agents), and, since #1417, the run's
// temp root when no other mount closes it - since #1473 also a TMPDIR
// under $HOME (ClosedRootsTmpfs), then the
// writable binds (after the tmpfs so a path under /tmp or the closed temp
// root is visible again), then the read-only binds
// last (so a read-only path inside a writable one stays read-only), and
// finally, for a restore, its resolv.conf over /etc/resolv.conf or the
// first hop of its link chain under /run (#1438 part b, #1465,
// ResolvConfBind), then /run remounted read-only (#1465, after every bind
// under it), then the home tmpfs and the closed roots under $HOME
// remounted read-only (#1473, HomeRemounts), then the working directory, the three
// environment flags (TMPDIR=/tmp,
// which makes the tmpfs the build's temp dir, DOTNET_EnableDiagnostics=0,
// #1473: no .NET process in the sandbox opens its diagnostics socket or
// its debugger FIFOs - hygiene, not a boundary, since each sandbox's own
// /tmp tmpfs already keeps separate sandboxes apart - and XDG_RUNTIME_DIR=/tmp,
// which the paragraph below explains), and `--` followed by the command.
//
// The sandbox sets XDG_RUNTIME_DIR=/tmp (#1017, #962): .NET keeps a named
// Mutex's state under that variable, and with it unset the runtime falls
// back to ~/.dotnet/corefx - which is closed here (the restore's read-only
// $HOME, the build's read-only SDK root), so a named Mutex in sandboxed
// code would abort there. /tmp is the sandbox's OWN tmpfs (the one closed
// above), so the named-mutex state never leaves the sandbox and the host's
// /run sockets stay hidden behind the second tmpfs (read-only inside, so
// the variable could not point anywhere writable there anyway). The restore and
// the build share this builder, so both sandboxes get the flag from the
// one place.
//
// The restore sandbox adds two stages to that shape (decision 0009 as
// amended 2026-10-28, #962), both no-ops when the BuildSandbox carries no
// RestoreHome - the probe never does, so its argument list is unchanged
// (as is the #1456 stage of the folders above $HOME, see the shape above):
// the read-only real $HOME mounts BEFORE the writable binds (a writable
// root under $HOME keeps its writable bind only as a mount nested inside
// the read-only $HOME; bound after the writable stage, the $HOME bind
// would cover those mounts and turn them read-only), and the throwaway
// binds - writable, one per non-warm $HOME path - mount between the
// writable and the read-only stage, so each nests inside the read-only
// $HOME (writable at its own path, read-only everywhere else under
// $HOME) while a read-only root under a throwaway path (an SDK under
// ~/.dotnet) still shows the real, read-only directory. The BUILD sandbox
// carries a RestoreHome since #1023 as well - reduced to the read-only
// bind (#1023: nothing under $HOME needs to be writable in a build, the
// few writes fall back to TMPDIR), so the early bind is its too and the
// writable throwaway stage stays empty for it. Since N13 item 6 it stays
// empty there in FULL: the build's reduced home carries no http-cache
// cover either, because the build's NuGet writes its http-cache into the
// run's own directory (the build's invocation names it through
// NUGET_HTTP_CACHE_PATH), so the build needs no writable place under the
// read-only $HOME and the real cache stays visible read-only through it.
// The restore's
// ONE CONFIGURED writable root under $HOME (#1033: the packages root
// alone - TMPDIR is no candidate, R1) rides the plain writable stage as
// an identity bind - nested inside the read-only $HOME exactly like a
// repository checked out under $HOME, no stage of its own. The WARM
// http-cache joins the RESTORE's throwaway stage (R2', amending R2): its
// OVERLAY - `--overlay-src <realCache> --tmp-overlay <realCache>`, the
// real cache the read-only lower layer and the restore's writes going to
// an invisible tmpfs upper layer - or, when bwrap predates 0.11.0 or the
// overlay mount failed its setup probe, the per-run throwaway bind of an
// EMPTY directory; in both shapes nothing the vulnerability refresh
// writes outlives the run and nothing is copied from the real cache. The
// RESTORE mounts that ONE cover - the shape decided once per run
// (RestoreHomeBinds' http-cache decision), never picked twice - and the
// build mounts none of it.
// The read-only
// stage itself then SKIPS the $HOME entry the plan lists (the double-bind
// fix, #962's test round): the one early bind already mounted it, and a
// second --ro-bind here - after the throwaway binds - would stack over
// them at the same path and hide them (the throwaway path would answer
// EROFS). The build's sandbox (M-3, #962) mounts the run's .nuget
// throwaway read-only at its $HOME path through the same
// ReadOnlyThrowawayBinds stage, so the build loads its analyzers from
// the packages the restore wrote into it. The build's read-only stage
// also carries the plan's identity --ro-bind of the throwaway root
// (<tempRoot>/restore-home, #962's Opus final round): the echo mounts
// the throwaway at its $HOME spelling only, while through --dev-bind / /
// the source spelling stays reachable at its own path - the same inodes
// (in local-ci the temp root is not under /tmp, so the closed /tmp tmpfs
// does not hide it) - and a repository target running before Csc could
// otherwise swap the policy analyzer DLLs through the source and restore
// them after the build, past the post-restore closure check. The
// identity bind is a different path than the echo's destination, so it
// stacks over nothing; the restore's own sandbox keeps the throwaway
// binds writable, because the restore is the step that populates them.
//
// Paths are passed verbatim, one ArgumentList entry each (no quoting, no
// joining - a value can never be split or turned into an extra switch).
// The sequence has ONE more part than the plan builds: the test-only seam
// of the extra arguments (ExtraArguments below), which is empty in
// production and reachable only from a friend assembly.
// Deduplication is ordinal and order-preserving: the caller lists paths in the
// order they should be mounted, and a duplicate of any earlier entry is
// dropped.
//
// A path that does not exist is skipped for --bind and --ro-bind (bwrap
// fails on a missing source). The single exception is the read-only binds:
// when the caller listed a read-only path that does not exist, this method
// throws `BuildSandboxException` (a typed sandbox-setup failure) naming the
// path rather than silently skipping it. The reason is fail-closed: a missing
// read-only root means the gate would otherwise run the build with an
// unprotected trusted root (or, in the policy-files case, no policy). The
// caller (`BuildProcess.RunAsync`) lets the exception propagate, and the
// lint maps it to the SY-SANDBOX exit-2 condition. Writable binds are still
// skipped silently: a writable bind that turns out to be missing is a
// caller mistake, but the build itself would just see an empty directory
// and the gate can decide from the build's behaviour.
public static class BuildSandboxArguments
{
    public const string BubblewrapExecutable = "bwrap";

    // The two mounts by name (#1043): the argument builder and the tmpfs
    // list read them from here, so a reordering of the list cannot swap them.
    public const string TmpMount = "/tmp";

    // #1465: the whole of /run is closed, not /run/user alone - the
    // Docker, libvirt and system D-Bus sockets and systemd-resolved's
    // socket sit beside it. RunUserMount stays for the refusals that name
    // the per-user part (SandboxBindValidator) and for the one place a
    // plan path may lie under /run (RequireNothingUnderClosedRun).
    public const string RunMount = "/run";

    public const string RunUserMount = "/run/user";

    // The legacy spelling of /run (#1465): on every current distribution a
    // link to it. A real directory there would be a second, open /run
    // beside the closed one, so the sandbox refuses it (ClosesRun). Public
    // for SkippedImportParser.UnderTmpfs, which reads it as /run.
    public const string VarRunMount = "/var/run";

    // The kernel's MAXSYMLINKS: at most this many links on
    // /etc/resolv.conf's chain (ResolvConfDestination), like the OS.
    private const int MaxResolvConfLinkHops = 40;

    // The restore's own network (#1438 part b): the programs' fixed names
    // (resolved through SandboxProgramTrust like bwrap), the mount its
    // resolv.conf covers, and the fixed parts of the chain in front of
    // bwrap (RestoreNetworkPrefix).
    public const string SetprivExecutable = "setpriv";

    public const string UnshareExecutable = "unshare";

    public const string PastaExecutable = "pasta";

    public const string ResolvConfMount = "/etc/resolv.conf";

    private const string SetprivDeathSignalOption = "--pdeathsig";

    private const string SetprivDeathSignal = "KILL";

    private const string CommandSeparator = "--";

    // The anchor's two unshares (RestoreNetworkPrefix): the outer one makes
    // the user and PID namespace and forks their init, the inner one is
    // that init and forks pasta. --kill-child is the parent-death signal
    // each sets on the child it forks.
    private const string UnshareKillChildOption = "--kill-child";

    private static readonly string[] _anchorNamespaceOptions =
    [
        "--user", "--map-current-user", "--pid", "--fork", UnshareKillChildOption, "--mount-proc",
    ];

    private static readonly string[] _pastaOptions =
    [
        "-f", "-q", "--config-net",
        "-t", "none", "-u", "none", "-T", "none", "-U", "none",
        "--no-map-gw", "--dns-forward",
    ];

    // The TEST-ONLY seam of the bwrap command line (#995 item 6): the extra
    // arguments a test appends to the sandbox's own options, so a test can
    // pass an argument the real bwrap rejects - a bind of a path that does
    // not exist, say - and see bwrap's OWN answer ("bwrap: Can't find source
    // path ...") instead of the gate's. It exists for that one purpose and
    // it MUST NEVER become an input channel: an environment variable, a
    // config key or a CLI flag that appended arguments to the sandbox's
    // command line would let anything that can set the gate's environment
    // steer the boundary the gate closes. The binds, the mounts and the
    // closed side channels ARE that boundary, and an appended argument can
    // undo every one of them (a writable bind over a trusted root, a
    // closed tmpfs reopened), so the gate would run the build under check
    // with the sandbox the attacker chose. That is why the seam is an
    // internal property of this class, reachable ONLY through the
    // InternalsVisibleTo the gate grants its own test projects, and why
    // PRODUCTION NEVER SETS IT: it is empty there, always, and the
    // argument list is exactly the one the plan builds.
    // The appended arguments go LAST among the sandbox's own options - after
    // the binds, the environment flags and the working directory, and
    // BEFORE the `--` that starts the command - so bwrap parses them as its
    // own options and not as arguments of the command it execs.
    // A TEST THAT SETS IT MUST SET IT BACK TO AN EMPTY LIST WHEN IT ENDS:
    // the seam is static, and it leaks into every test that runs after it.
    // The seam is never null: its type says the list is there, and the
    // refusal below says it again where the list enters the argument
    // sequence (a null list would spread into the sequence as a null
    // reference, and the sequence is the boundary the gate closes).
    internal static IReadOnlyList<string> ExtraArguments { get; set; } = [];

    // The mounts the sandbox closes with tmpfs before binding anything back:
    // a file sitting above every bound root and under one of these is
    // invisible to the build even though the host sees it. The sandbox-plan
    // side (`Sy11a.Lint.Check.AncestorBuildFiles`) walks up from the project
    // directory using this list - since #1473 through ClosedMounts below,
    // which adds the home tmpfs - so the walked-up build inputs those mounts
    // would hide can be bound read-only one by one.
    public static IReadOnlyList<string> TmpfsMounts { get; } = [TmpMount, RunMount];

    // #1473: every mount a sandbox with the real $HOME `home` hides behind a
    // tmpfs - TmpfsMounts, then ~/.cache, ~/.ssh and ~/.gnupg and the run's
    // TMPDIR when it lies under $HOME (SandboxHomeTmpfs). The one list every
    // reader that asks "would the sandbox hide this path?" judges by (the
    // walked-up build files, the NuGet bind validator, the profile
    // workspace, the skipped-import logger, the run-tree closure), so a
    // build file or feed under ~/.cache is bound back or refused exactly as
    // one under /tmp. A null `home` (no $HOME known) is TmpfsMounts alone.
    public static IReadOnlyList<string> ClosedMounts(string? home) => SandboxHomeTmpfs.ClosedMounts(home);

    // #1474: the host's POSIX shared memory and message queues. /dev/shm is
    // a world-writable tmpfs every process of the host shares (shm_open,
    // named semaphores), /dev/mqueue the mqueue file system; through
    // --dev-bind / / both were the host's. Each gets a fresh mount of its
    // own after the seed and the folders above $HOME (HomeAncestorBinds),
    // when the folder exists on the host.
    private const string ShmMount = "/dev/shm";

    private const string MqueueMount = "/dev/mqueue";


    public static IReadOnlyList<string> Build(
        BuildSandbox sandbox,
        string workingDirectory,
        string executable,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        RequireWritableRootsOutsideMounts(sandbox, workingDirectory);
        RequireNothingUnderClosedRun(sandbox, workingDirectory, executable);
        bool closesRun = ClosesRun(RunMount, VarRunMount);
        IReadOnlyList<string> homeTmpfs = sandbox.RestoreHome is { } home ? SandboxHomeTmpfs.Resolved(home.Home) : [];
        IReadOnlyList<string> closedHomeMounts = ClosedHomeMounts(homeTmpfs, sandbox.ClosedRoots, sandbox.RestoreHome);
        RequireNoBindOverClosedHomeMounts(sandbox, closedHomeMounts);
        RequireWorkingDirectoryBound(sandbox, workingDirectory, ClosedTmpfsMounts(closesRun, homeTmpfs, sandbox.ClosedRoots));

        return
        [
            "--unshare-pid", "--unshare-ipc",
            .. NetworkNamespace(sandbox.OwnNetwork),
            "--new-session", "--die-with-parent",
            "--dev-bind", "/", "/",
            .. HomeAncestorBinds(sandbox.RestoreHome),
            .. GateStoreAncestorBinds(sandbox),
            .. DeviceIpcTmpfs(ShmMount, MqueueMount),
            "--proc", "/proc",
            "--tmpfs", TmpMount,
            .. ClosedRunTmpfs(closesRun),
            .. RestoreHomeBind(sandbox.RestoreHome),
            .. HomeTmpfs(homeTmpfs),
            .. ClosedRootsTmpfs(sandbox.ClosedRoots, sandbox.RestoreHome),
            .. WritableBinds(sandbox.WritablePaths, workingDirectory),
            .. GateStoreWritableRootBinds(sandbox, workingDirectory, ClosedTmpfsMounts(closesRun, homeTmpfs, sandbox.ClosedRoots)),
            .. ThrowawayBinds(sandbox.RestoreHome),
            .. ReadOnlyThrowawayBinds(sandbox.ReadOnlyThrowawayBinds),
            .. ReadOnlyBinds(sandbox, closedHomeMounts),
            .. ResolvConfBind(sandbox.OwnNetwork),
            .. ReadOnlyRun(closesRun),
            .. HomeRemounts(closedHomeMounts),
            "--setenv", "TMPDIR", "/tmp",
            "--setenv", "DOTNET_EnableDiagnostics", "0",
            "--setenv", "XDG_RUNTIME_DIR", "/tmp",
            "--chdir", workingDirectory,
            .. NotNull(ExtraArguments),
            "--",
            executable,
            .. arguments,
        ];
    }

    // The network namespace (#1437, #1438 part b). A sandbox whose plan
    // names no network of its own (BuildSandbox.OwnNetwork null, the
    // default - fail closed) gets --unshare-net: no network at all.
    // Abstract unix sockets live in the network namespace and no tmpfs
    // closes them, so with the host's namespace shared the sandboxed code
    // would reach the host's X server (peer-uid auth, XTEST: keystrokes
    // into a terminal start a process outside the sandbox that outlives it
    // and can rewrite gate-verified files after the closure checks), the
    // session manager's ICE socket and every other abstract listener. The
    // build runs --no-restore and needs no network. A restore fetches from
    // NuGet, so its plan names pasta's namespace (RestoreNetwork): pasta
    // has made the user and the network namespace before bwrap starts
    // (RestoreNetworkPrefix), so bwrap adds no --unshare-net and instead
    // maps the host user's real uid and gid back inside pasta's user
    // namespace, where the user is root - the restore sees $HOME and the
    // repository owned by itself, as under the plain sandbox. Inside
    // pasta's user namespace bwrap starts as uid 0 with every capability
    // in its bounding set, so it drops them all (--cap-drop ALL, the PR
    // #1471 review's m1): the restore runs with an empty bounding set, as
    // under the plain sandbox's own user namespace.
    private static IReadOnlyList<string> NetworkNamespace(RestoreNetwork? ownNetwork)
    {
        if (ownNetwork is null)
        {
            return ["--unshare-net"];
        }

        return
        [
            "--unshare-user",
            "--uid", RealUserIdentity.UserId().ToString(CultureInfo.InvariantCulture),
            "--gid", RealUserIdentity.GroupId().ToString(CultureInfo.InvariantCulture),
            "--cap-drop", "ALL",
        ];
    }

    // The restore's resolv.conf (#1438 part b): the gate-written file
    // naming pasta's DNS forwarder (RestoreNetwork.Prepare), bound
    // read-only over /etc/resolv.conf after every other bind, so nothing
    // the plan binds covers it. The host's resolv.conf names a resolver
    // the namespace cannot reach (a stub on the host's loopback), so the
    // restore would resolve nothing without it. A file that does not
    // exist fails closed, like any missing read-only path: the restore
    // never runs with a resolver the gate did not write.
    // Since #1465 the destination is ResolvConfDestination: where
    // /etc/resolv.conf is a link into /run (Fedora's systemd-resolved
    // stub), the closed /run tmpfs leaves it dangling and bwrap cannot
    // bind onto it, so the file mounts at the link chain's first hop under
    // /run instead - a fresh mount point inside the sandbox's own tmpfs,
    // which the read-only remount after it (ReadOnlyRun) then keeps.
    private static IReadOnlyList<string> ResolvConfBind(RestoreNetwork? ownNetwork)
    {
        if (ownNetwork is null)
        {
            return [];
        }

        if (!File.Exists(ownNetwork.ResolvConfPath))
        {
            throw new BuildSandboxException(
                $"sandbox read-only path does not exist: {ownNetwork.ResolvConfPath} (the restore's resolv.conf, #1438)");
        }

        return ["--ro-bind", ownNetwork.ResolvConfPath, ResolvConfDestination()];
    }

    // The production chain: the host's own links, files and folders alike,
    // read one hop at a time (FileSystemInfo.LinkTarget: null for a path
    // that is no link or does not exist).
    internal static string ResolvConfDestination() => ResolvConfDestination(path => new FileInfo(path).LinkTarget);

    // Where the restore's resolv.conf mounts (#1465), given a one-hop
    // readlink (null: no link): /etc/resolv.conf walked the way the kernel
    // walks it (PathHelper.ResolveFinal's walk) - folder by folder, each
    // folder of the path and of every link's target asked for a link, ONE
    // link at a time, a relative target taken against the link's resolved
    // folder and `..` against the resolved prefix. Since the #1465 review
    // the folders count too: a hop's text alone misses a folder link
    // outside /etc (/etc/resolv.conf -> /srv/dns/stub.conf with /srv/dns
    // -> /run/systemd/resolve), and the lookup inside the sandbox, which
    // still sees the host's links outside /run, would dangle in the closed
    // tmpfs. Once the walk is at or under /run it asks no more: inside the
    // sandbox /run is its own fresh tmpfs, where the host's links under
    // /run do not exist and bwrap creates plain folders. /var/run counts
    // as /run: ClosesRun has refused a /var/run that is not a link to /run
    // before this runs. A walk that ends under /run is the destination
    // (Fedora: /run/systemd/resolve/stub-resolv.conf); one that ends
    // outside /run (a plain file, the Debian and container shape) keeps
    // /etc/resolv.conf itself, as before #1465. A loop (the walk back at a
    // link with the same rest of the path to go), or more links followed
    // than the kernel follows (MAXSYMLINKS, every link counted, folder
    // links included), is the fail-closed BuildSandboxException: the gate
    // cannot say which file the restore's resolver lookups would read.
    // Folders go through the same delegate, so a test drives any chain
    // without touching the host's /etc.
    internal static string ResolvConfDestination(Func<string, string?> readLink)
    {
        ArgumentNullException.ThrowIfNull(readLink);
        Queue<string> pending = new(ResolvConfMount.Split('/', StringSplitOptions.RemoveEmptyEntries));
        string current = "/";
        HashSet<string> followed = [with(StringComparer.Ordinal)];
        while (pending.TryDequeue(out string? segment))
        {
            current = ResolvConfStep(current, segment);
            if (segment is "." or ".." || PathHelper.EqualsOrUnder(current, RunMount, StringComparison.Ordinal))
            {
                continue;
            }

            if (readLink(current) is { } target)
            {
                (current, pending) = FollowResolvConfLink(current, target, pending, followed);
            }
        }

        return current.StartsWith(RunMount + "/", StringComparison.Ordinal) ? current : ResolvConfMount;
    }

    // One segment onto the resolved prefix: `.` stays, `..` climbs (never
    // above /), a name appends; /var/run reads as /run (ClosesRun).
    private static string ResolvConfStep(string current, string segment)
    {
        string next = segment switch
        {
            "." => current,
            ".." => ResolvConfParent(current),
            _ => current is "/" ? "/" + segment : current + "/" + segment,
        };
        return string.Equals(next, VarRunMount, StringComparison.Ordinal) ? RunMount : next;
    }

    private static string ResolvConfParent(string current)
    {
        int cut = current.LastIndexOf('/', StringComparison.Ordinal);
        return cut <= 0 ? "/" : current[..cut];
    }

    // One followed link (#1465 review): counted against the cap (each
    // entry of `followed` is one link followed), refused when the walk was
    // at this link before with the same rest to go (a loop), and the
    // target's segments queued in front of the rest - from / for a rooted
    // target, from the link's folder for a relative one.
    private static (string Current, Queue<string> Pending) FollowResolvConfLink(
        string link, string target, Queue<string> rest, HashSet<string> followed)
    {
        if (followed.Count >= MaxResolvConfLinkHops)
        {
            throw new BuildSandboxException(
                $"{ResolvConfMount} passes through more than {MaxResolvConfLinkHops} links; the restore sandbox cannot place its resolv.conf (decision 0009, #1465)");
        }

        if (!followed.Add(link + "\0" + string.Join('/', rest)))
        {
            throw new BuildSandboxException(
                $"{ResolvConfMount} is a link loop (at {link}); the restore sandbox cannot place its resolv.conf (decision 0009, #1465)");
        }

        Queue<string> pending = new(target.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (string segment in rest)
        {
            pending.Enqueue(segment);
        }

        string current = target.StartsWith('/', StringComparison.Ordinal) ? "/" : ResolvConfParent(link);
        return (current, pending);
    }

    // The program and the argument list that start a sandbox (#1438 part
    // b), given bwrap's own argument list (Build): bwrap by its resolved
    // path for a sandbox with no network of its own, else setpriv by its
    // resolved path with the anchor and the pasta chain in front of bwrap
    // (RestoreNetworkPrefix without its first entry: setpriv's path is
    // the program). BuildProcess and the probes start a sandbox through
    // this one shape, so they cannot drift apart on the chain.
    public static (string Program, IReadOnlyList<string> Arguments) Command(BuildSandbox sandbox, IReadOnlyList<string> bubblewrapArguments)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(bubblewrapArguments);
        if (sandbox.OwnNetwork is not { } network)
        {
            return (sandbox.BubblewrapPath, bubblewrapArguments);
        }

        IReadOnlyList<string> arguments = [.. SetprivArguments(network), sandbox.BubblewrapPath, .. bubblewrapArguments];
        return (network.SetprivPath, arguments);
    }

    // The argv in front of bwrap for a restore's own network (#1438 part
    // b), the setpriv path first. The first part is the chain's lifetime
    // anchor (the PR #1471 review's M1): no pasta and no sandbox under it
    // outlives the gate's starting thread (BuildProcess starts the chain
    // on DedicatedThreadProcessStarter's thread), the tie --die-with-parent
    // gives a plain bwrap. A parent-death signal alone cannot carry it:
    // pasta clears the one setpriv sets when it changes its credentials
    // for its own user namespace, and survives its parent - with bwrap and
    // the restore under it - reparented. The kernel does carry it through
    // a PID namespace instead: when a PID namespace's init dies, every
    // process in it dies. bwrap cannot be that anchor, because it sets
    // no_new_privs, and pasta's command then execs without the
    // capabilities it needs (CAP_SETFCAP) to map the host user back.
    // - setpriv --pdeathsig KILL: the outer unshare gets SIGKILL when the
    //   starting thread ends; it changes no credentials of its own that
    //   clear the signal (its user namespace is a child it owns).
    // - unshare --user --map-current-user --pid --fork --kill-child
    //   --mount-proc: a user namespace (the host user mapped to itself)
    //   and a PID namespace, whose init it forks with the parent-death
    //   signal SIGKILL; a fresh /proc, which pasta needs to join the
    //   namespaces it makes (without it pasta answers "Failed to join
    //   network namespace").
    // - unshare --kill-child: the PID namespace's init, which changes no
    //   credentials and so keeps the signal; it forks pasta and passes
    //   pasta's exit code through. When the outer unshare dies, the init
    //   dies, and the kernel kills pasta, both bwraps and the restore.
    // - pasta -f -q: in the foreground (it is the process the anchor waits
    //   for, and it passes the child's exit code through), quiet.
    // - --config-net: pasta configures the namespace's interface, address
    //   and routes, so the restore has a network at all.
    // - -t none -u none -T none -U none: no port is forwarded, inbound
    //   from the host or outbound to the host's loopback, TCP or UDP.
    // - --no-map-gw: the gateway address does not map to the host, so
    //   no host listener is reachable through it.
    // - --dns-forward: pasta's DNS forwarder, the one resolver the
    //   gate's resolv.conf names (RestoreNetwork.DnsForwardAddress).
    // - `--`: everything after it is the command pasta runs - bwrap.
    public static IReadOnlyList<string> RestoreNetworkPrefix(RestoreNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        return [network.SetprivPath, .. SetprivArguments(network)];
    }

    // The prefix without its first entry: setpriv's own arguments, up to
    // and including the `--` after which pasta's command (bwrap) follows.
    private static IReadOnlyList<string> SetprivArguments(RestoreNetwork network)
    {
        return
        [
            SetprivDeathSignalOption, SetprivDeathSignal, CommandSeparator,
            network.UnsharePath, .. _anchorNamespaceOptions, CommandSeparator,
            network.UnsharePath, UnshareKillChildOption, CommandSeparator,
            network.PastaPath, .. _pastaOptions, RestoreNetwork.DnsForwardAddress, CommandSeparator,
        ];
    }

    // The seam's own refusal, where the seam's list enters the argument
    // sequence: the list is never null, and a null one would spread into
    // the sequence as a null reference - the sequence is the boundary the
    // gate closes. The refusal is a method of its own because the name in
    // an ArgumentException must name a real parameter (MA0015), and the
    // list is a property here, not a parameter of Build.
    // The parameter is NOT nullable, the way Build's own parameters are
    // not: this method refuses a null list, so a caller may not pass one
    // (RCS1256 - a null check on a nullable parameter is an invalid one),
    // and the check stays the runtime refusal for the friend assembly
    // that hands the seam a null list.
    private static IReadOnlyList<string> NotNull(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments;
    }

    // The read-only real $HOME (#962 restore, #1023 build), mounted
    // BEFORE the writable binds - the one read-only bind that must not
    // come last: a later bind at a shallower path covers every earlier
    // mount below it, so placed in the read-only stage it would cover the
    // writable binds of a repository or build working directory under
    // $HOME and turn them read-only, while placed here it only puts the
    // whole of $HOME read-only and lets the writable binds nest inside it
    // (the throwaway binds nest inside it the same way). Like any missing
    // read-only path, a $HOME that does not exist fails closed - the
    // decision allows no sandbox, restore or build, without the read-only
    // $HOME. The message is RestoreHome.MissingHomeMessage (n-8): the
    // plan's own check (RestoreHomeBinds.ResolveHome) fails with the same
    // shape, so the layers name the one condition one way.
    private static IReadOnlyList<string> RestoreHomeBind(RestoreHome? home)
    {
        if (home is null)
        {
            return [];
        }

        if (!Directory.Exists(home.Home))
        {
            throw new BuildSandboxException(RestoreHome.MissingHomeMessage(home.Home));
        }

        return ["--ro-bind", home.Home, home.Home];
    }

    // #1456: every folder above the real $HOME, mounted on itself, right
    // after the --dev-bind / / seed. The read-only $HOME bind closes what
    // lies under $HOME, but not the folders above it: through --dev-bind /
    // / the sandboxed code runs as the gate's account, and where that
    // account can write a folder above $HOME (a $HOME under ~/.cache or
    // /srv/ci, say) it could rename that folder - rename(2) of an ANCESTOR
    // of a mount point is allowed, only the mount point itself is busy -
    // and plant another tree, with another $HOME, at the old spelling for
    // the next run: its NuGet.Config, packages and SDK would pass the gate.
    // A folder that is itself a mount point cannot be renamed or removed
    // (EBUSY), so each folder from the first one below / down to $HOME's
    // parent becomes one: an identity --dev-bind, which changes no mode and
    // no write right (what was writable stays writable, nothing new
    // becomes so). The sandboxed code holds no capabilities, so it cannot
    // unmount or move these mounts to uncover the folder below (they are
    // not MNT_LOCKED in bwrap's own namespace; a further nested user
    // namespace would get them locked).
    // The paths are the REAL ones (PathHelper.ResolveFinal): a bind of a
    // linked spelling would make the link's target a mount point, not the
    // link's own folder; the link itself is SandboxHomeGuards.ResolveHome's
    // to judge (a link the account could repoint is refused there).
    // The order is load-bearing twice. Top-down: a later bind of a higher
    // folder would cover the earlier mounts below it, and the lower
    // folders would be plain directories again. Before every tmpfs (/dev/shm
    // and the /dev/mqueue mount of DeviceIpcTmpfs, /tmp, /run, HomeTmpfs,
    // ClosedRootsTmpfs): a bind after a tmpfs would mount the host's folder
    // back over it and reopen what the tmpfs closed (the #1417 closed run
    // roots, the host's /dev/shm for a $HOME under /dev); placed before, a
    // $HOME under /tmp, /run or /dev/shm
    // has its ancestors covered by that tmpfs, and the sandbox's
    // own tmpfs then holds whatever is renamed there (a closed run root
    // that contains $HOME is refused since #1473). No home (the probe)
    // binds nothing. A missing $HOME fails closed with the read-only
    // bind's own words (the message RestoreHomeBind gives), and a $HOME
    // whose real path cannot be resolved fails closed too: the sandbox
    // would not know which folders to keep in place.
    private static IReadOnlyList<string> HomeAncestorBinds(RestoreHome? home)
    {
        if (home is null)
        {
            return [];
        }

        if (!Directory.Exists(home.Home))
        {
            throw new BuildSandboxException(RestoreHome.MissingHomeMessage(home.Home));
        }

        string real = PathHelper.ResolveFinal(home.Home)
            ?? throw new BuildSandboxException(
                $"$HOME ({home.Home}) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the sandbox cannot keep the folders above it in place (decision 0009, #1456)");

        return IdentityDevBinds(AncestorsBelowRoot(real));
    }

    // The folders above `real` from the first one below / down to its
    // parent, top-down (HomeAncestorBinds' walk, shared with the gate
    // stores' since #1506).
    private static List<string> AncestorsBelowRoot(string real)
    {
        List<string> ancestors = [];
        string? ancestor = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(real));
        while (!string.IsNullOrEmpty(ancestor) && !string.Equals(Path.GetPathRoot(ancestor), ancestor, StringComparison.Ordinal))
        {
            ancestors.Add(ancestor);
            ancestor = Path.GetDirectoryName(ancestor);
        }

        ancestors.Reverse();
        return ancestors;
    }

    // Each folder mounted on itself in the given (top-down) order: an
    // identity --dev-bind, which changes no mode and no write right, so a
    // writable folder stays writable and the folder becomes a mount point
    // that cannot be renamed or removed (EBUSY; HomeAncestorBinds).
    private static IReadOnlyList<string> IdentityDevBinds(IEnumerable<string> folders)
    {
        List<string> result = [];
        foreach (string folder in folders)
        {
            result.Add("--dev-bind");
            result.Add(folder);
            result.Add(folder);
        }

        return result;
    }

    // #1506 (the Opus final review's MAJOR): the gate stores
    // (BuildSandbox.GateStores) kept in place. The read-only binds of
    // `<store>/sy11a.*` stop writes inside those folders, but rename(2) of
    // an ANCESTOR of a mount point is allowed: code that can write a folder
    // above a store could move the store away (or the folder above it) and
    // plant `<store>/sy11a.lint/<ver>/tools/...` at the old spelling for the
    // next gate run. So each store, and every folder above it, becomes a
    // mount point of its own, as the folders above $HOME do (#1456), in two
    // stages. This one, right after HomeAncestorBinds and before every
    // tmpfs: a store outside the real $HOME gets itself and each folder from
    // the first one below / down to it, top-down, but those
    // HomeAncestorBinds already mounts and the real $HOME itself (a second
    // bind would cover the mounts made after them); placed before every
    // tmpfs and every other bind, it covers nothing, and the later binds
    // nest inside it. A store under the real $HOME lies under the read-only
    // $HOME bind; inside a writable root it is the second stage's
    // (GateStoreWritableRootBinds). Each store must be a directory at its
    // own (real) spelling, else the sandbox fails closed: it would not know
    // which folders to keep in place.
    private static IReadOnlyList<string> GateStoreAncestorBinds(BuildSandbox sandbox)
    {
        if (sandbox.GateStores is not { Count: > 0 } stores)
        {
            return [];
        }

        string? realHome = sandbox.RestoreHome is { } home ? PathHelper.ResolveFinal(home.Home) : null;
        HashSet<string> pinned = realHome is { Length: > 0 } ? [with(StringComparer.Ordinal), .. AncestorsBelowRoot(realHome), TrimTrailingSeparator(realHome)] : [with(StringComparer.Ordinal)];
        List<string> folders = [];
        foreach (string store in stores)
        {
            RequireGateStoreInPlace(store);
            if (realHome is { Length: > 0 } && PathHelper.EqualsOrUnder(store, realHome, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string folder in AncestorsBelowRoot(store).Append(store))
            {
                if (!pinned.Contains(folder) && !folders.Contains(folder, StringComparer.Ordinal))
                {
                    folders.Add(folder);
                }
            }
        }

        return IdentityDevBinds(folders);
    }

    // #1506: the second stage, right after the writable binds and before
    // the throwaway and read-only binds: a store strictly inside a writable
    // root (the repository, a writable home root, the run directory, the
    // restore's packages root) gets each folder from that root's child down
    // to itself, top-down, mounted on itself - the writable bind of the
    // root covers the first stage's mounts there. Only a writable root
    // that IS a mount point after WritableBinds (MountedWritableRoots) is
    // skipped; every other folder on the way is mounted on itself - the
    // covered working directory, which gets no bind (#1396), and a root a
    // later bind covers, included (an identity --dev-bind keeps either
    // writable only because its source is the very host folder the
    // covering writable bind exposes, so the mount adds no right and takes
    // none). A folder that is or contains another mount made before
    // this stage (a mounted writable root, a closed tmpfs, the read-only
    // $HOME) is refused, fail closed: its bind would cover that mount.
    // Roots compare by their real path, the spelling the stores carry.
    private static IReadOnlyList<string> GateStoreWritableRootBinds(BuildSandbox sandbox, string workingDirectory, IReadOnlyList<string> closedMounts)
    {
        if (sandbox.GateStores is not { Count: > 0 } stores)
        {
            return [];
        }

        List<string> mounted = MountedWritableRoots(sandbox.WritablePaths, workingDirectory);
        string[] earlier = [.. mounted, .. closedMounts.Select(mount => RealOrNormalized(mount)), .. OptionalHome(sandbox.RestoreHome)];
        List<string> folders = [];
        foreach (string store in stores)
        {
            foreach (string folder in mounted.SelectMany(root => FoldersInsideRoot(store, root)))
            {
                if (mounted.Contains(folder, StringComparer.Ordinal) || folders.Contains(folder, StringComparer.Ordinal))
                {
                    continue;
                }

                RequireNoEarlierMountAtOrUnder(folder, store, earlier, mounted);
                folders.Add(folder);
            }
        }

        return IdentityDevBinds(folders);
    }

    // The folders from `root`'s child down to `store`, top-down, when the
    // store lies strictly inside the root; none otherwise.
    private static IEnumerable<string> FoldersInsideRoot(string store, string root)
    {
        if (string.Equals(root, store, StringComparison.Ordinal) || !PathHelper.EqualsOrUnder(store, root, StringComparison.Ordinal))
        {
            return [];
        }

        return AncestorsBelowRoot(store).Append(store).Where(folder => !string.Equals(folder, root, StringComparison.Ordinal) && PathHelper.EqualsOrUnder(folder, root, StringComparison.Ordinal));
    }

    // A path's real spelling (PathHelper.ResolveFinal), else its normalised
    // full spelling, without a trailing separator.
    private static string RealOrNormalized(string path) =>
        TrimTrailingSeparator(PathHelper.ResolveFinal(path) is { Length: > 0 } real ? real : PathHelper.NormalizeAbsolute(path));

    // The restore's $HOME by its real path, when the sandbox carries one.
    private static IEnumerable<string> OptionalHome(RestoreHome? home) =>
        home is null ? [] : [RealOrNormalized(home.Home)];

    // #1506: a folder of the second stage must not be, or contain, a mount
    // made before it (GateStoreWritableRootBinds). The remedy follows the
    // mount's kind: a mounted writable root (`writableMounts`) gets the
    // NUGET_PACKAGES advice, any other mount (a closed tmpfs, the read-only
    // $HOME) the neutral one.
    private static void RequireNoEarlierMountAtOrUnder(string folder, string store, IReadOnlyList<string> earlierMounts, IReadOnlyList<string> writableMounts)
    {
        if (earlierMounts.FirstOrDefault(mount => PathHelper.EqualsOrUnder(mount, folder, StringComparison.Ordinal)) is not { } covered)
        {
            return;
        }

        string remedy = writableMounts.Contains(covered, StringComparer.Ordinal)
            ? "point NUGET_PACKAGES at a folder outside the repository and the other writable roots of the sandbox"
            : $"move the gate store out from under {covered}";
        throw new BuildSandboxException(
            $"the folder {folder} above the gate store {store} is or contains the mount {covered} the sandbox makes before it; mounting the folder on itself to keep the store in place would cover that mount; {remedy} (decision 0009, #1506)");
    }

    // #1506: a gate store is a directory at its own real spelling when the
    // sandbox starts, else the sandbox cannot tell which folders keep it in
    // place, and is refused.
    private static void RequireGateStoreInPlace(string store)
    {
        string? real = PathHelper.ResolveFinal(store);
        if (Directory.Exists(store) && real is { Length: > 0 } && string.Equals(TrimTrailingSeparator(real), store, StringComparison.Ordinal))
        {
            return;
        }

        throw new BuildSandboxException(
            $"the gate store {store} is not a directory at its own spelling ({real ?? $"unresolvable: {PathHelper.UnresolvableReason}"}); the sandbox cannot keep the gate's tool folders in it in place (decision 0009, #1506)");
    }

    // #1474: a tmpfs over /dev/shm and a fresh mqueue over /dev/mqueue,
    // right after the folders above $HOME (HomeAncestorBinds, which must
    // come before every tmpfs: a --dev-bind of /dev or /dev/shm after this
    // tmpfs would mount the host's /dev/shm back), each only when the folder exists on the
    // host (bwrap would create a missing mount point through the writable
    // seed). --unshare-ipc gives the sandbox its own System V IPC and its
    // own mqueue namespace, but the host's /dev/shm files and the host's
    // mqueue mount stayed visible and writable through the seed: a named
    // semaphore or a shared-memory segment the host's processes open was a
    // channel out. The paths are parameters so a test can drive a host
    // without either folder.
    internal static IReadOnlyList<string> DeviceIpcTmpfs(string shm, string mqueue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shm);
        ArgumentException.ThrowIfNullOrWhiteSpace(mqueue);
        List<string> result = [];
        if (Directory.Exists(shm))
        {
            result.Add("--tmpfs");
            result.Add(shm);
        }

        if (Directory.Exists(mqueue))
        {
            result.Add("--mqueue");
            result.Add(mqueue);
        }

        return result;
    }

    // #1473: the tmpfs over each home folder SandboxHomeTmpfs.Resolved
    // returned (their real paths, refused there when a link leads out of
    // $HOME), placed right after RestoreHomeBind: a tmpfs before the
    // read-only $HOME bind is covered by it (the #1473 probe, bwrap
    // 0.11.0). They come before ClosedRootsTmpfs: a closed root under one
    // of them then gets its mount point inside that folder's tmpfs, where
    // in the other order the folder's tmpfs would cover the closed root and
    // its read-only remount would fail (the same probe).
    private static IReadOnlyList<string> HomeTmpfs(IReadOnlyList<string> folders)
    {
        List<string> result = [];
        foreach (string folder in folders)
        {
            result.Add("--tmpfs");
            result.Add(folder);
        }

        return result;
    }

    // #1473: the home tmpfs and each closed root at or under $HOME
    // remounted read-only, after ReadOnlyRun - after the last bind, so
    // every mount point under them is made before. bwrap's remount is not
    // recursive, so a writable bind under one stays writable; the tmpfs
    // itself becomes read-only, so sandboxed code can neither plant a
    // socket the next sandbox would see through a bind nor rename the
    // folders the binds sit in. A closed root outside $HOME keeps its
    // pre-#1473 shape (no remount).
    private static IReadOnlyList<string> HomeRemounts(IReadOnlyList<string> closedHomeMounts)
    {
        List<string> result = [];
        foreach (string mount in closedHomeMounts)
        {
            result.Add("--remount-ro");
            result.Add(mount);
        }

        return result;
    }

    // #1473: what the sandbox closes under $HOME - each home tmpfs folder
    // (SandboxHomeTmpfs.Resolved, real paths), then each closed root at or
    // under $HOME by either of its spellings (SandboxHomeTmpfs.HomeSpellings,
    // PR #1484 review minor 2: a home reached through a linked parent is
    // spelled /home/u in RestoreHome.Home while the closed TMPDIR comes
    // resolved, /var/home/u/...). HomeRemounts remounts them read-only, and
    // the bind guards keep a bind from landing on or over one
    // (RequireNoBindOverClosedHomeMounts) or a covering read-only path from
    // being dropped under one (ReadOnlyBinds).
    private static IReadOnlyList<string> ClosedHomeMounts(IReadOnlyList<string> homeTmpfs, IReadOnlyList<string>? closedRoots, RestoreHome? home)
    {
        return home is null || closedRoots is null
            ? homeTmpfs
            : [.. homeTmpfs, .. closedRoots.Where(root => SandboxHomeTmpfs.AtOrUnderHome(root, home.Home))];
    }

    // #1465: /run is closed whole. Before it the tmpfs covered /run/user
    // alone (the D-Bus session bus and the other per-user sockets), and
    // through --dev-bind / / the rest stayed reachable: the Docker socket
    // (root on the host for an account in the docker group, and a
    // container that rewrites gate-verified files after the closure
    // checks), libvirt's, the system D-Bus, and systemd-resolved's
    // io.systemd.Resolve socket, a DNS channel out of a sandbox with
    // --unshare-net (nss-resolve answers through it). A tmpfs here, after
    // HomeAncestorBinds and before ClosedRootsTmpfs and every bind, gives
    // the binds under /run/user/<uid> (a checkout or run tree there) fresh
    // mount points inside the sandbox's own tmpfs; /var/run follows,
    // being a link to /run (ClosesRun). A host without /run (a minimal
    // container) gets no tmpfs and no remount: there is nothing to close.
    private static IReadOnlyList<string> ClosedRunTmpfs(bool closesRun) => closesRun ? ["--tmpfs", RunMount] : [];

    // The closed /run read-only (#1465), after ResolvConfBind - the last
    // bind, and the last mount point bwrap creates under /run: a mount
    // point created after the remount would hit a read-only tmpfs. Nothing
    // a restore or a build writes belongs under /run, and a read-only
    // tmpfs keeps sandboxed code from renaming the folders the binds
    // under it sit in (/run/systemd/resolve around the resolv.conf). The
    // remount is bwrap's non-recursive one, so a writable bind under
    // /run/user/<uid> stays writable.
    private static IReadOnlyList<string> ReadOnlyRun(bool closesRun) => closesRun ? ["--remount-ro", RunMount] : [];

    // Whether the sandbox closes `run` (/run in production): true when it
    // exists. `varRun` (/var/run) must be absent or a link that resolves
    // to `run`'s real path, else the fail-closed BuildSandboxException: a
    // real /var/run directory would be a second /run beside the closed
    // one, with the host's sockets in it (#1465). The paths are parameters
    // so a test can drive both shapes without the host's /run.
    internal static bool ClosesRun(string run, string varRun)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(run);
        ArgumentException.ThrowIfNullOrWhiteSpace(varRun);
        if (new FileInfo(varRun).LinkTarget is null)
        {
            if (Directory.Exists(varRun) || File.Exists(varRun))
            {
                throw new BuildSandboxException($"{varRun} is not a link to {run} (decision 0009, #1465)");
            }
        }
        else if (!string.Equals(TrimTrailingSeparator(ResolveRunPath(varRun)), TrimTrailingSeparator(ResolveRunPath(run)), StringComparison.Ordinal))
        {
            throw new BuildSandboxException($"{varRun} is not a link to {run} (decision 0009, #1465)");
        }

        return Directory.Exists(run);
    }

    // The real path of /run or /var/run for ClosesRun. Null (a link loop,
    // an unreadable link) is the fail-closed BuildSandboxException, never
    // the spelling instead (#1465 review): PathHelper's null means
    // untrusted. A missing /run resolves to its own spelling, so a host
    // without /run still gets no tmpfs rather than a refusal.
    private static string ResolveRunPath(string path)
    {
        return PathHelper.ResolveFinal(path)
            ?? throw new BuildSandboxException(
                $"{path} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the gate cannot tell whether the sandbox closes /run (decision 0009, #1465)");
    }

    // #1417: the run's temp root the plan closes (BuildSandbox.ClosedRoots,
    // BuildSandboxPlan: a root that the /tmp and /run tmpfs above do not
    // cover - a TMPDIR such as /var/tmp, and since #1473 the run's TMPDIR
    // under $HOME, whose sockets and FIFOs the read-only $HOME bind left
    // reachable) gets a tmpfs of its own, here with the other tmpfs, after
    // the read-only $HOME and the home tmpfs (HomeTmpfs) and before every
    // bind; a root at or under $HOME is remounted read-only after the last
    // bind (HomeRemounts), and a root that is $HOME or contains it is
    // refused (RequireNotCoveringHome, #1473). The binds after it mount the run directory, the gate files
    // and the throwaways back, their sources resolved on the host, so the
    // sandboxed code sees what the plan binds from the run tree and nothing
    // else - the shape a TMPDIR under /tmp always had. Through --dev-bind /
    // / the tree was writable as a whole: a hard link from a gate file to a
    // path the build could write later, a rename of the tree and a planted
    // one in its place. A hard link across two mounts is EXDEV, and a mount
    // point cannot be renamed (EBUSY). A missing root is the fail-closed
    // BuildSandboxException: bwrap would create the mount point through
    // the writable host root.
    private static IReadOnlyList<string> ClosedRootsTmpfs(IReadOnlyList<string>? roots, RestoreHome? home)
    {
        if (roots is null || roots.Count is 0)
        {
            return [];
        }

        List<string> result = [];
        foreach (string root in roots)
        {
            if (!Directory.Exists(root))
            {
                throw new BuildSandboxException(
                    $"sandbox closed run temp root does not exist: {root}; the sandbox closes the gate's run tree with a tmpfs there and does not create it on the host (decision 0009, #1417)");
            }

            RequireNotCoveringHome(root, home);
            result.Add("--tmpfs");
            result.Add(root);
        }

        return result;
    }

    // #1473: a closed root that is $HOME or contains it - as spelled or by
    // its real path - is refused, fail closed: its tmpfs would hide the
    // read-only $HOME and every root of the plan under it. Since #1473 a
    // TMPDIR under $HOME is closed whole, so a TMPDIR equal to $HOME is
    // refused before any plan (RunTempDirectory); this is the builder's own
    // guard for any plan that names such a root. $HOME counts by its
    // spelling and its real path (SandboxHomeTmpfs.HomeSpellings, PR #1484
    // review minor 2). No home (the probe) has no $HOME to hide.
    private static void RequireNotCoveringHome(string root, RestoreHome? home)
    {
        if (home is null)
        {
            return;
        }

        string real = PathHelper.ResolveFinal(root)
            ?? throw new BuildSandboxException(
                $"sandbox closed run temp root {root} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the gate cannot tell whether its tmpfs would hide $HOME (decision 0009, #1473)");
        string[] spellings = [root, real];
        foreach (string candidate in spellings)
        {
            string normalizedCandidate = TrimTrailingSeparator(PathHelper.NormalizeAbsolute(candidate));
            if (SandboxHomeTmpfs.HomeSpellings(home.Home).Any(homeSpelling => PathHelper.EqualsOrUnder(homeSpelling, normalizedCandidate, StringComparison.Ordinal)))
            {
                throw new BuildSandboxException(
                    $"sandbox closed run temp root {root} is $HOME ({home.Home}) or contains it; its tmpfs would hide the read-only $HOME (decision 0009, #1473)");
            }
        }
    }

    // Order-preserving ordinal dedup: a path that appears twice is bound
    // once, the first occurrence wins, and the order stays as the caller
    // listed. The dedup matters because the writable binds mount over
    // the read-only seed, and a second bind on the same path would be a
    // no-op that the caller did not intend. A missing path is skipped
    // silently (see the class comment).
    //
    // #1396: the working directory gets no bind of its own when it lies
    // strictly under another writable path of the list (the repository, the
    // run directory, the restore's packages root): it is writable through
    // that root already, and a bind of its own would make it a mount point
    // that bwrap resolves by its spelling on every sandbox - after code in
    // an earlier one renamed a parent and left a link into $HOME, that bind
    // would land on the real home state. Without it, --chdir is all that
    // follows the spelling, and the plan refuses a spelling through a link
    // (Sy11a.Lint.Check.WorkingDirectorySpelling).
    private static IReadOnlyList<string> WritableBinds(IReadOnlyList<string> paths, string workingDirectory)
    {
        List<string> result = [];
        foreach (string path in BoundWritablePaths(paths, workingDirectory))
        {
            result.Add("--bind");
            result.Add(path);
            result.Add(path);
        }

        return result;
    }

    // The writable paths WritableBinds binds, in its order: each one once,
    // when it exists, but the working directory a writable root of the
    // list already covers (CoveredWorkingDirectory). The one list the
    // stage emits and the gate stores' second stage reads (#1506,
    // MountedWritableRoots), so the two cannot disagree.
    private static List<string> BoundWritablePaths(IReadOnlyList<string> paths, string workingDirectory)
    {
        string? coveredWorkingDirectory = CoveredWorkingDirectory(paths, workingDirectory);
        List<string> bound = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string path in paths)
        {
            if (coveredWorkingDirectory is not null
                && string.Equals(TrimTrailingSeparator(PathHelper.NormalizeAbsolute(path)), coveredWorkingDirectory, StringComparison.Ordinal))
            {
                continue;
            }

            if (seen.Add(path) && (Directory.Exists(path) || File.Exists(path)))
            {
                bound.Add(path);
            }
        }

        return bound;
    }

    // #1506 (the follow-up review's M1): the writable roots that ARE mount
    // points once WritableBinds ran, by their real paths (RealOrNormalized):
    // the paths it binds (BoundWritablePaths - not the covered working
    // directory, which gets no bind), but a root strictly inside one bound
    // AFTER it, whose later bind covers the earlier mount (the restore's
    // packages root outside $HOME is bound before the repository holding
    // it, BuildSandboxPlan.WritablePaths).
    private static List<string> MountedWritableRoots(IReadOnlyList<string> paths, string workingDirectory)
    {
        string[] bound = [.. BoundWritablePaths(paths, workingDirectory).Select(path => RealOrNormalized(path))];
        List<string> mounted = [];
        for (int index = 0; index < bound.Length; index++)
        {
            string root = bound[index];
            bool covered = bound.Skip(index + 1).Any(later => !string.Equals(later, root, StringComparison.Ordinal) && PathHelper.EqualsOrUnder(root, later, StringComparison.Ordinal));
            if (!covered && !mounted.Contains(root, StringComparer.Ordinal))
            {
                mounted.Add(root);
            }
        }

        return mounted;
    }

    // The working directory, normalised, when one of its proper ancestors is
    // a writable path of the list - by the spelling, or by the real paths of
    // both (#1396's review: a root spelled through a link above it still
    // covers the working directory getcwd reports by its real path, and a
    // bind of its own would be the mount point the comment above refuses);
    // null otherwise. A path that does not resolve matches by spelling only;
    // the working directory's own entry is no root of itself (through a link
    // its real path could be one of its spelled ancestors).
    private static string? CoveredWorkingDirectory(IReadOnlyList<string> paths, string workingDirectory)
    {
        string normalized = TrimTrailingSeparator(PathHelper.NormalizeAbsolute(workingDirectory));
        HashSet<string> roots = [with(StringComparer.Ordinal)];
        foreach (string path in paths)
        {
            string normalizedPath = TrimTrailingSeparator(PathHelper.NormalizeAbsolute(path));
            if (string.Equals(normalizedPath, normalized, StringComparison.Ordinal))
            {
                continue;
            }

            _ = roots.Add(normalizedPath);
            if (PathHelper.ResolveFinal(path) is { } realPath)
            {
                _ = roots.Add(TrimTrailingSeparator(realPath));
            }
        }

        string? realWorkingDirectory = PathHelper.ResolveFinal(workingDirectory) is { } resolved ? TrimTrailingSeparator(resolved) : null;
        return HasProperAncestorIn(normalized, roots) || (realWorkingDirectory is not null && HasProperAncestorIn(realWorkingDirectory, roots))
            ? normalized
            : null;
    }

    private static bool HasProperAncestorIn(string path, HashSet<string> roots)
    {
        for (string? ancestor = Path.GetDirectoryName(path); ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
        {
            if (roots.Contains(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // The restore sandbox's throwaway binds (#962): writable, one per
    // non-warm $HOME path, mounted between the writable and the read-only
    // stage - inside the read-only $HOME (mounted by RestoreHomeBind above)
    // they are the only writable subpaths under $HOME, and a read-only root
    // below one of them (an SDK under ~/.dotnet), mounted after them in the
    // read-only stage, still shows the real, read-only directory inside the
    // throwaway. Since #1033 (R2') the WARM http-cache rides the same
    // stage in one of two shapes: its OVERLAY (`--overlay-src <realCache>
    // --tmp-overlay <realCache>`, RestoreHome.HttpCacheOverlay - the real
    // cache is the read-only lower layer, the restore's writes go to an
    // invisible tmpfs upper layer, nothing is copied) or, on the fallback
    // (RestoreHome.HttpCacheThrowaway), the plain --bind of an EMPTY
    // per-run throwaway directory. Unlike every other bind, source and
    // destination differ (the throwaway shape): the source is the per-run
    // throwaway directory under the run
    // directory, the destination the real $HOME path, whose empty mount
    // point RestoreHomeBinds created beforehand - bwrap resolves a bind's
    // destination on the host and cannot create the mount point inside the
    // read-only $HOME bind. Either side missing here is the fail-closed
    // BuildSandboxException: silently skipping the bind would leave the
    // path read-only, and the restore would then fail on its first write
    // with a read-only error whose cause no report names; the gate never
    // falls back to a writable real directory and never drops the
    // read-only $HOME bind instead.
    //
    // The BUILD sandbox reaches this stage with NOTHING (#1023, and since
    // N13 item 6 not even the http-cache's cover): its reduced home
    // carries no throwaway of the three paths and no http-cache cover
    // (BuildSandboxPlan.ReduceHomeForBuild) - the build's NuGet writes
    // its http-cache into the run's own directory, which the build's
    // invocation names through NUGET_HTTP_CACHE_PATH, so the build needs
    // no writable place under the read-only $HOME. The restore's shape
    // (RestoreHomeBinds' one decision per run) rides this stage alone, so
    // the two sandboxes can never disagree on it.
    private static IReadOnlyList<string> ThrowawayBinds(RestoreHome? home)
    {
        if (home is null
            || (home.ThrowawayBinds.Count is 0 && home.HttpCacheThrowaway is null && home.HttpCacheOverlay is null))
        {
            return [];
        }

        List<string> result = [];
        List<ThrowawayBind> binds = [.. home.ThrowawayBinds];
        if (home.HttpCacheThrowaway is { } httpCache)
        {
            binds.Add(httpCache);
        }

        result.AddRange(ThrowawayBindEntries(binds, "--bind", "throwaway"));
        if (home.HttpCacheOverlay is { } overlay)
        {
            result.AddRange(HttpCacheOverlayEntries(overlay));
        }

        return result;
    }

    // The warm http-cache OVERLAY's own argument pair (R2', #1033): the
    // overlay source declaration and the tmpfs overlay stacked on the same
    // real cache path, emitted inside the throwaway stage so the overlay
    // nests inside the read-only $HOME bind exactly like the throwaway
    // binds do. Source and Destination both name the real cache
    // (RestoreHome.HttpCacheOverlay) - the overlay is an IDENTITY mount,
    // so a differing pair is a bug, not a configuration, and is refused
    // fail closed (#1065) rather than emitted with one side silently
    // replaced by the other. A missing real cache is the fail-closed
    // BuildSandboxException like every missing throwaway side. The RESTORE
    // mounts this pair; the build's reduced home carries no overlay
    // (N13 item 6), so the build's argument list has no http-cache entry
    // at all.
    private static IReadOnlyList<string> HttpCacheOverlayEntries(ThrowawayBind overlay)
    {
        if (!string.Equals(overlay.Source, overlay.Destination, StringComparison.Ordinal))
        {
            throw new BuildSandboxException(
                $"sandbox http-cache overlay source {overlay.Source} and destination {overlay.Destination} differ; the overlay is an identity mount of the real cache, and a differing pair is a bug, not a configuration (decision 0009, #1033, #1065)");
        }

        if (!Directory.Exists(overlay.Destination))
        {
            throw new BuildSandboxException(
                $"sandbox http-cache overlay source does not exist: {overlay.Destination} (decision 0009, #962, #1033)");
        }

        return ["--overlay-src", overlay.Destination, "--tmp-overlay", overlay.Destination];
    }

    // The loop both throwaway stages above and below share: per bind,
    // either side missing is the fail-closed BuildSandboxException
    // naming the path (never a silently skipped bind - the two callers'
    // comments say what that would cost), else the stage's switch and
    // the two paths as one triple. `kind` is the stage the refusal
    // messages name ("throwaway" for the restore's writable binds,
    // "read-only throwaway" for the build's echo) and `bindSwitch` the
    // stage's bwrap switch ("--bind" / "--ro-bind"); the message text
    // is the pinned contract, so the interpolation changes nothing.
    // Directory.Exists follows links: that a source resolves as spelled
    // (#1415) is the plan's check, made when the throwaways are created and
    // again before every reused restore plan (RestoreHomeBinds).
    private static IReadOnlyList<string> ThrowawayBindEntries(IReadOnlyList<ThrowawayBind> binds, string bindSwitch, string kind)
    {
        List<string> result = [];
        foreach (ThrowawayBind bind in binds)
        {
            if (!Directory.Exists(bind.Source))
            {
                throw new BuildSandboxException(
                    $"sandbox {kind} source does not exist: {bind.Source} (for the restore path {bind.Destination}; decision 0009, #962)");
            }

            if (!Directory.Exists(bind.Destination))
            {
                throw new BuildSandboxException(
                    $"sandbox {kind} mount point does not exist: {bind.Destination} (decision 0009, #962)");
            }

            result.Add(bindSwitch);
            result.Add(bind.Source);
            result.Add(bind.Destination);
        }

        return result;
    }

    // The BUILD sandbox's read-only echo of the run's .nuget throwaway
    // (M-3, #962 - BuildSandbox.ReadOnlyThrowawayBinds): when the restore
    // wrote the run's packages into the throwaway, the build must load
    // them from there, so the throwaway mounts read-only AT the real
    // $HOME/.nuget path - between the writable and the read-only stage,
    // like the restore's writable throwaways, so a read-only destination
    // under it (the NuGet chain's user config) resolves through the echo.
    // Either side missing is the fail-closed BuildSandboxException, never
    // a silently skipped bind: the build would then load its analyzers
    // from an empty real root and fail with a cause no report names.
    // The echo alone is not the whole close: the throwaway's SOURCE
    // spelling stays writable at its own path through --dev-bind / / -
    // the same inodes the echo serves - so the plan (BuildSandboxPlan.For)
    // also puts the throwaway root into the build's read-only paths as an
    // identity bind; see the class comment (#962's Opus final round).
    private static IReadOnlyList<string> ReadOnlyThrowawayBinds(IReadOnlyList<ThrowawayBind>? binds)
    {
        if (binds is null || binds.Count is 0)
        {
            return [];
        }

        return ThrowawayBindEntries(binds, "--ro-bind", "read-only throwaway");
    }

    // Refuses, fail closed, the geometry no bind order can serve (#1042,
    // M-3): a writable root of the plan - a WritablePaths entry or the
    // working directory - STRICTLY inside the destination of a throwaway,
    // an http-cache overlay or an echo. bwrap resolves a bind's destination
    // inside the new root, so under such a mount the root is either gone
    // (the mount covers it) or, when a symlink planted in the throwaway
    // points at the real tree, the writable repository would be mounted
    // over an echoed analyzer package. Neither a re-bind after the mount
    // nor a skip is safe, so the plan is refused, the way #1070's delta
    // refuses a working directory at or inside a read-only root. A root
    // EQUAL to a destination is the mount's own path and an ANCESTOR of a
    // destination is the writable stage the mount nests inside; both stay.
    // The http-cache destinations join the list when the home carries that
    // cover - the restore's shape; the build's reduced home carries none
    // (N13 item 6), so the build mounts no cover to collide with.
    // Paths compare as normalised full paths (PathHelper.NormalizeAbsolute,
    // no trailing separator), ordinal.
    private static void RequireWritableRootsOutsideMounts(BuildSandbox sandbox, string workingDirectory)
    {
        IReadOnlyList<string> destinations = MountDestinations(sandbox);
        foreach (string root in sandbox.WritablePaths.Append(workingDirectory))
        {
            string normalizedRoot = TrimTrailingSeparator(PathHelper.NormalizeAbsolute(root));
            foreach (string destination in destinations)
            {
                string normalizedDestination = TrimTrailingSeparator(PathHelper.NormalizeAbsolute(destination));
                if (!string.Equals(normalizedRoot, normalizedDestination, StringComparison.Ordinal)
                    && PathHelper.EqualsOrUnder(normalizedRoot, normalizedDestination, StringComparison.Ordinal))
                {
                    throw new BuildSandboxException(
                        $"sandbox writable root {root} lies inside the mount destination {destination}; the mount would cover it or, through a planted link, put it over an echoed package, and no bind order keeps both (decision 0009, #1042)");
                }
            }
        }
    }

    // The destinations of the throwaway binds, the http-cache throwaway and
    // overlay (the restore's home only), the read-only echoes, and the
    // read-only stage's tmpfs overlays (#1536), in that order.
    private static IReadOnlyList<string> MountDestinations(BuildSandbox sandbox)
    {
        List<string> destinations = [];
        if (sandbox.RestoreHome is { } home)
        {
            destinations.AddRange(home.ThrowawayBinds.Select(bind => bind.Destination));
            if (home.HttpCacheThrowaway is { } throwaway)
            {
                destinations.Add(throwaway.Destination);
            }

            if (home.HttpCacheOverlay is { } overlay)
            {
                destinations.Add(overlay.Destination);
            }
        }

        if (sandbox.ReadOnlyThrowawayBinds is { } echoes)
        {
            destinations.AddRange(echoes.Select(bind => bind.Destination));
        }

        if (sandbox.OverlayPaths is { } overlays)
        {
            destinations.AddRange(overlays);
        }

        return destinations;
    }

    // #1473 (PR #1484 review minor 5): no bind of the plan lands on or over
    // a mount the sandbox closes under $HOME (ClosedHomeMounts: a home tmpfs
    // folder, a closed root under $HOME). Every bind comes after those
    // tmpfs, so a writable root equal to ~/.cache, or a read-only path that
    // contains it (/home, say), would mount the host's folder back over the
    // tmpfs - its sockets and FIFOs reachable again - and HomeRemounts would
    // then remount the host's folder, not the tmpfs. A bind UNDER one (a
    // repository or run tree under ~/.cache, a tool's packages folder) gets
    // a fresh mount point inside the tmpfs and stays allowed. Checked: the
    // writable paths, the read-only paths but the read-only $HOME's own
    // entry (ReadOnlyBinds skips it; its bind comes before the tmpfs), and
    // every throwaway, overlay and echo destination (MountDestinations);
    // each as spelled and by its real path (PathHelper.ResolveFinal; an
    // unresolvable path is checked as spelled, and the bind of such a path
    // fails on its own). Fail closed: SY-SANDBOX before bwrap starts.
    private static void RequireNoBindOverClosedHomeMounts(BuildSandbox sandbox, IReadOnlyList<string> closedHomeMounts) =>
        RequireNoBindOverClosedHomeMounts(PlanBinds(sandbox), closedHomeMounts);

    // The guard above on a plain list of bind paths (each side of every
    // bind), shared with sy11a-test's small-tier sandbox (#1485), which
    // closes the same home folders after its read-only / seed.
    public static void RequireNoBindOverClosedHomeMounts(IEnumerable<string> binds, IReadOnlyList<string> closedHomeMounts)
    {
        ArgumentNullException.ThrowIfNull(binds);
        ArgumentNullException.ThrowIfNull(closedHomeMounts);
        if (closedHomeMounts.Count is 0)
        {
            return;
        }

        foreach (string bind in binds)
        {
            IReadOnlyList<string> spellings = SpelledAndReal(bind);
            if (closedHomeMounts.FirstOrDefault(closed => spellings.Any(spelling => PathHelper.EqualsOrUnder(closed, spelling, StringComparison.Ordinal))) is { } mount)
            {
                throw new BuildSandboxException(
                    $"sandbox bind {bind} is or contains {mount}, which the sandbox closes with a tmpfs under $HOME; the bind would mount the host's folder back over it and reopen the sockets and FIFOs the tmpfs closes; bind a folder under it instead (decision 0009, #1473)");
            }
        }
    }

    // `path` normalised without a trailing separator, then its real path
    // (PathHelper.ResolveFinal) when that resolves and differs: the two
    // spellings the closed-home-mount guards (and the NuGet bind
    // validator's TMPDIR refusal, Sy11a.Lint.Check.SandboxBindValidator)
    // compare.
    public static IReadOnlyList<string> SpelledAndReal(string path)
    {
        string spelled = TrimTrailingSeparator(PathHelper.NormalizeAbsolute(path));
        return PathHelper.ResolveFinal(path) is { Length: > 0 } resolved
            && !string.Equals(TrimTrailingSeparator(resolved), spelled, StringComparison.Ordinal)
                ? [spelled, TrimTrailingSeparator(resolved)]
                : [spelled];
    }

    // #1465: no path of the plan lies in the closed /run - each entry
    // checked as spelled and by its real path (PathHelper.ResolveFinal), so
    // a link into /run is refused like the spelling. The tmpfs would hide
    // what lies there (a bind back under it would reopen exactly the host
    // sockets the tmpfs closes), so the plan is refused, fail closed. The
    // one part a plan may use is strictly under /run/user/<real uid>/ (a
    // checkout or run tree under $XDG_RUNTIME_DIR): its binds get fresh
    // mount points inside the sandbox's tmpfs, and the user's own runtime
    // directory holds nothing the other sandboxes' closures depend on.
    // The paths: the writable and read-only paths, the working directory,
    // the closed roots, both sides of every throwaway, http-cache cover and
    // echo, the restore's $HOME, the gate's resolv.conf and the executable
    // (when fully qualified: a bare name resolves through PATH inside the sandbox).
    // The resolv.conf's DESTINATION is the gate's own mount point
    // (ResolvConfDestination) and is not a plan path.
    private static void RequireNothingUnderClosedRun(BuildSandbox sandbox, string workingDirectory, string executable)
    {
        List<string> paths = [.. sandbox.WritablePaths, .. sandbox.ReadOnlyPaths, workingDirectory];
        if (sandbox.ClosedRoots is { } closedRoots)
        {
            paths.AddRange(closedRoots);
        }

        if (sandbox.RestoreHome is { } home)
        {
            paths.Add(home.Home);
            AddBindSides(paths, home.ThrowawayBinds);
            AddBindSides(paths, [.. OptionalBind(home.HttpCacheThrowaway), .. OptionalBind(home.HttpCacheOverlay)]);
        }

        if (sandbox.ReadOnlyThrowawayBinds is { } echoes)
        {
            AddBindSides(paths, echoes);
        }

        if (sandbox.OwnNetwork is { } network)
        {
            paths.Add(network.ResolvConfPath);
        }

        if (Path.IsPathFullyQualified(executable))
        {
            paths.Add(executable);
        }

        foreach (string path in paths)
        {
            if (LiesInClosedRun(path))
            {
                throw new BuildSandboxException(
                    $"sandbox path {path} lies under /run, which every sandbox closes (Docker, libvirt, system D-Bus sockets) (decision 0009, #1465)");
            }

            // A real path that cannot be resolved (a link loop, an unreadable
            // link) is refused, not checked as spelled (#1465 review):
            // PathHelper's null means untrusted. A missing path is no such
            // case - it resolves to its own spelling - so a plan path the
            // run creates later still passes.
            string real = PathHelper.ResolveFinal(path)
                ?? throw new BuildSandboxException(
                    $"sandbox path {path} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); the gate cannot tell whether it lies under the closed /run (decision 0009, #1465)");
            if (LiesInClosedRun(real))
            {
                throw new BuildSandboxException(
                    $"sandbox path {path} resolves to {real}, which lies under /run, which every sandbox closes (Docker, libvirt, system D-Bus sockets) (decision 0009, #1465)");
            }
        }
    }

    private static IReadOnlyList<ThrowawayBind> OptionalBind(ThrowawayBind? bind) => bind is null ? [] : [bind];

    private static void AddBindSides(List<string> paths, IReadOnlyList<ThrowawayBind> binds)
    {
        foreach (ThrowawayBind bind in binds)
        {
            paths.Add(bind.Source);
            paths.Add(bind.Destination);
        }
    }

    // At or under /run, and not strictly under /run/user/<real uid>/
    // (normalised, ordinal). The uid is read only for a path under /run.
    private static bool LiesInClosedRun(string path)
    {
        string normalized = TrimTrailingSeparator(PathHelper.NormalizeAbsolute(path));
        if (!PathHelper.EqualsOrUnder(normalized, RunMount, StringComparison.Ordinal))
        {
            return false;
        }

        string userRuntime = RunUserMount + "/" + RealUserIdentity.UserId().ToString(CultureInfo.InvariantCulture) + "/";
        return !normalized.StartsWith(userRuntime, StringComparison.Ordinal);
    }

    private static string TrimTrailingSeparator(string path)
    {
        string trimmed = path.TrimEnd('/');
        return trimmed.Length is 0 ? "/" : trimmed;
    }

    // Read-only binds come after the writable binds so a read-only path
    // that lies inside a writable one stays read-only. A missing
    // read-only path is reported as `BuildSandboxException`: silently
    // skipping it would leave that trusted root unprotected, and the
    // gate must fail closed (decision 0009, "Failure"). The plans' real
    // $HOME (the restore's since #962, the build's since #1023) is the
    // one entry SKIPPED here (the double-bind fix, #962): the plan keeps
    // it in the list (the skipped-import check counts it as a covered
    // root), but this stage runs AFTER the throwaway binds, and a second
    // --ro-bind at the same path would stack over them and hide the
    // throwaway mounts - the one early RestoreHomeBind already covers it.
    //
    // The same shadow in the GENERAL (#1070): any entry of this stage that
    // COVERS a writable root of the plan (equals it or is an ancestor of
    // it) re-asserts read-only over the writable bind the stage before
    // mounted - a checkout (or another writable root the plan needs,
    // repository, build working directory, run directory, a kept writable
    // home root) that shares a prefix under $HOME with a read-only root
    // of the plan loses its writability to this stage, and the sandboxed
    // build fails on its first write. A writable path of the plan is
    // therefore never re-bound read-only here: an entry inside the early
    // read-only $HOME bind is SKIPPED, because that bind already keeps
    // the entry's whole subtree read-only - only the shadow over the
    // writable root is removed, nothing loses protection (the #962
    // double-bind fix, generalized). The skip's premise is PLAN-SIDE and
    // named as such: the subtree really is read-only only because the
    // plan's M-2 walk (BuildSandboxPlan.RequireHomePathsSound, both
    // plans since #1023/#1070) link-checked every component of the entry
    // below $HOME - this layer cannot verify that itself, and a
    // hand-built BuildSandbox that bypassed the plan would skip a linked
    // covering entry unrefused. An entry OUTSIDE the early bind's
    // subtree would lose its only read-only protection when dropped, so
    // it is the fail-closed BuildSandboxException instead, naming the
    // read-only path and the covered writable root - never a silently
    // unprotected trusted root; the wording says "the sandbox" and not
    // one sandbox's name because this builder serves the restore and the
    // build alike and cannot tell them apart (the plan-side refusals
    // carry that subject, BuildSandboxPlan). The covering check runs
    // BEFORE the existence check below on purpose: a covering entry that
    // does not exist is refused (or, inside $HOME, skipped - the early
    // bind covers only what exists) with the covering reason, the
    // precise one, and not with "does not exist". Narrow binds INSIDE a
    // writable root (the #499 affected selection, the #962 throwaway-
    // root identity bind) cover no writable root and stay. The one
    // covering geometry the plan now refuses outright is the BUILD
    // WORKING DIRECTORY at or inside a read-only root (#1070's delta
    // round, BuildSandboxPlan.RequireWorkingDirectoryOutsideReadOnly-
    // Roots): the process cwd is nobody's fresh tree, and a writable
    // bind inside a trusted folder is a hole, not a break - the skip's
    // remaining covering cases are the plan's other writable roots, each
    // guarded on its own (the repository by TrustRoots' both-direction
    // guard, the run directory by being the gate's own fresh tree, the
    // kept home roots by RestoreHomeBinds' R1/R3).
    // Since #1473 (PR #1484 review minor 3) the skip
    // holds only where the read-only $HOME bind still shows the path: a
    // covering entry at or under a closed home mount (ClosedHomeMounts: a
    // home tmpfs folder such as ~/.cache, or a closed root under $HOME) is
    // hidden by that tmpfs, not protected by the $HOME bind, so it is
    // refused like an entry outside $HOME.
    private static IReadOnlyList<string> ReadOnlyBinds(BuildSandbox sandbox, IReadOnlyList<string> closedHomeMounts)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        IReadOnlyList<string> paths = sandbox.ReadOnlyPaths;
        string? restoreHome = sandbox.RestoreHome?.Home;

        List<string> result = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (string path in paths)
        {
            if (!seen.Add(path))
            {
                continue;
            }

            if (restoreHome is not null && string.Equals(path, restoreHome, StringComparison.Ordinal))
            {
                continue;
            }

            if (restoreHome is not null
                && CoveredWritablePath(path, sandbox.WritablePaths) is { } coveredWritable)
            {
                RequireNotUnderClosedHomeMount(path, coveredWritable, closedHomeMounts);
                if (PathHelper.EqualsOrUnder(path, restoreHome, StringComparison.Ordinal))
                {
                    continue;
                }

                throw new BuildSandboxException(
                    $"sandbox read-only path {path} covers the writable root {coveredWritable} of the plan but lies outside the read-only $HOME bind {restoreHome}; dropping it would leave the trusted root unprotected, and the sandbox cannot keep the writable root writable under it (decision 0009, #1070)");
            }

            if (!Directory.Exists(path) && !File.Exists(path))
            {
                throw new BuildSandboxException(
                    $"sandbox read-only path does not exist: {path}");
            }

            if (IsOverlayPath(sandbox.OverlayPaths, path))
            {
                result.AddRange(OverlayMountEntries(path));
                continue;
            }

            result.Add("--ro-bind");
            result.Add(path);
            result.Add(path);
        }

        return result;
    }

    // #1536: whether `path` is one of the plan's overlay entries
    // (BuildSandbox.OverlayPaths), the entries this stage mounts as an
    // identity tmpfs overlay instead of a plain --ro-bind. The comparison
    // is ordinal, like every other containment this builder applies.
    private static bool IsOverlayPath(IReadOnlyList<string>? overlays, string path) =>
        overlays is { Count: > 0 } && overlays.Contains(path, StringComparer.Ordinal);

    // #1536: the identity tmpfs overlay pair of one read-only entry - the
    // same pair the http-cache cover mounts (HttpCacheOverlayEntries) - at
    // this stage's own position and order, so the guards that judged the
    // entry as a bind still hold for the mount it becomes: the real path is
    // the overlay's read-only lower layer, and the writes of the step land
    // in an upper layer that dies with the sandbox. The remounts after this
    // stage are bwrap's non-recursive ones, so the overlay keeps its own
    // mode the same way a writable bind under a closed home tmpfs does.
    private static IReadOnlyList<string> OverlayMountEntries(string path) =>
        ["--overlay-src", path, "--tmp-overlay", path];

    // #1473: a covering read-only entry at or under a closed home mount
    // (by its spelling or real path) is refused with #1070's reason: the
    // tmpfs there hides it, so the read-only $HOME bind does not protect it.
    private static void RequireNotUnderClosedHomeMount(string path, string coveredWritable, IReadOnlyList<string> closedHomeMounts)
    {
        IReadOnlyList<string> spellings = SpelledAndReal(path);
        if (closedHomeMounts.FirstOrDefault(closed => spellings.Any(spelling => PathHelper.EqualsOrUnder(spelling, closed, StringComparison.Ordinal))) is not { } mount)
        {
            return;
        }

        throw new BuildSandboxException(
            $"sandbox read-only path {path} covers the writable root {coveredWritable} of the plan but lies under {mount}, which the sandbox closes with a tmpfs under $HOME, so the read-only $HOME bind does not cover it; dropping it would leave the trusted root unprotected, and the sandbox cannot keep the writable root writable under it (decision 0009, #1070, #1473)");
    }

    // The first writable path of the plan that `path` covers - equals it
    // or is an ancestor of it - so the fail-closed refusal above can name
    // the covered root, or null when it covers none. Ordinal, like every
    // other containment the sandbox argument builder applies (Linux
    // only).
    private static string? CoveredWritablePath(string path, IReadOnlyList<string> writablePaths)
    {
        foreach (string writable in writablePaths)
        {
            if (PathHelper.EqualsOrUnder(writable, path, StringComparison.Ordinal))
            {
                return writable;
            }
        }

        return null;
    }

    // The paths the plan binds after the tmpfs: the writable paths, the
    // read-only paths but the read-only $HOME's own entry (ReadOnlyBinds
    // skips it; its bind comes before the tmpfs), and every throwaway,
    // overlay and echo destination (MountDestinations). The two bind guards
    // (RequireNoBindOverClosedHomeMounts, RequireWorkingDirectoryBound)
    // judge this one list.
    private static IEnumerable<string> PlanBinds(BuildSandbox sandbox)
    {
        string? home = sandbox.RestoreHome?.Home;
        return sandbox.WritablePaths
            .Concat(sandbox.ReadOnlyPaths.Where(path => !string.Equals(path, home, StringComparison.Ordinal)))
            .Concat(MountDestinations(sandbox));
    }

    // Every mount Build closes with a tmpfs before the binds: /tmp, /run
    // when the host has it (ClosesRun), the home tmpfs folders and the
    // closed roots.
    private static IReadOnlyList<string> ClosedTmpfsMounts(bool closesRun, IReadOnlyList<string> homeTmpfs, IReadOnlyList<string>? closedRoots)
    {
        List<string> mounts = [TmpMount];
        if (closesRun)
        {
            mounts.Add(RunMount);
        }

        mounts.AddRange(homeTmpfs);
        mounts.AddRange(closedRoots ?? []);
        return mounts;
    }

    // #1473: the working directory lies where the sandbox shows it. Under a
    // mount Build closes with a tmpfs (ClosedTmpfsMounts: /tmp, /run, a home
    // tmpfs folder such as ~/.cache, a closed root) it is visible only when
    // a bind of the plan (PlanBinds) is it or an ancestor of it; otherwise
    // bwrap's --chdir fails inside the sandbox (a caller's cwd under a
    // checkout in ~/.cache, the arch tool's restore before #1473). Each
    // spelling of the working directory (SpelledAndReal) that lies under a
    // closed mount needs a bind over that spelling. A working directory the
    // plan binds or covers (WritableBinds, CoveredWorkingDirectory) passes.
    // Fail closed: SY-SANDBOX before bwrap starts, naming the folder.
    private static void RequireWorkingDirectoryBound(BuildSandbox sandbox, string workingDirectory, IReadOnlyList<string> closedMounts) =>
        RequireWorkingDirectoryBound(PlanBinds(sandbox), workingDirectory, closedMounts);

    // The guard above on a plain list of bind paths, shared with
    // sy11a-test's small-tier sandbox (#1485): its --chdir target must lie
    // in a bound folder once ~/.cache and the others are closed.
    public static void RequireWorkingDirectoryBound(IEnumerable<string> planBinds, string workingDirectory, IReadOnlyList<string> closedMounts)
    {
        ArgumentNullException.ThrowIfNull(planBinds);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentNullException.ThrowIfNull(closedMounts);
        IReadOnlyList<string> mounts = [.. closedMounts.SelectMany(mount => SpelledAndReal(mount))];
        IReadOnlyList<string> binds = [.. planBinds.SelectMany(bind => SpelledAndReal(bind))];
        foreach (string spelling in SpelledAndReal(workingDirectory))
        {
            if (mounts.FirstOrDefault(mount => PathHelper.EqualsOrUnder(spelling, mount, StringComparison.Ordinal)) is not { } closed
                || binds.Any(bind => PathHelper.EqualsOrUnder(spelling, bind, StringComparison.Ordinal)))
            {
                continue;
            }

            throw new BuildSandboxException(
                $"sandbox working directory {workingDirectory} lies under {closed}, which the sandbox closes with a tmpfs, and no bind of the plan mounts it back; bwrap could not chdir into it; start the step in a folder the plan binds (decision 0009, #1473)");
        }
    }
}