using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Shared bubblewrap flag list builder for `check`'s small-tier test run
// (R-071, S-5) and `mutate`'s small-tier Stryker run (case 0002 M4, lab L2):
// the standard sandbox flags (`--unshare-user`, `--unshare-net`,
// `--unshare-pid`, `--unshare-ipc`, `--new-session`, `--die-with-parent`,
// the read-only `/`, `--dev`,
// `--proc`, the `--tmpfs /tmp` and, since #1470, the `--tmpfs /run`), the
// read-only repository bind, the
// writable tmp-overlay on the caller-chosen directory (coverlet's in-place
// instrumentation for `check`, Stryker's working-tree writes for `mutate`),
// the writable bind on the caller-chosen target (the project's results
// directory for `check`,
// the per-run Stryker directory for `mutate` - the same dir holds the
// config file and the `out/` subdirectory Stryker writes the report to,
// so binding the per-run dir is enough; R-090), any caller-chosen extra
// read-only binds (the Stryker version folder, and the resolved NuGet
// packages folder for `mutate`), the short
// `TMPDIR=/tmp` plus the unset `TESTINGPLATFORM_PIPE_DIRECTORY` (so MTP's
// Unix-domain socket path stays under the 103-byte limit; see lab #132),
// `XDG_RUNTIME_DIR=/tmp` (runtime 10.0.13 creates a named mutex at exit
// under XDG_RUNTIME_DIR, and coverlet's tracker aborts - exit 134 - when
// the directory is missing or read-only inside the sandbox; #1017), the
// `--chdir` to the caller's working directory, and finally `--` and
// the command to run inside the sandbox. Centralising the flag list keeps
// the two callers from drifting on the order or the read-only roots.
// `--die-with-parent` arms PR_SET_PDEATHSIG for the *forking thread*, so both
// callers start bwrap through Sy11a.Gate.DedicatedThreadProcessStarter, whose parked
// thread keeps the forking thread alive for the child's whole life.
// `--unshare-pid` gives the sandbox a pid namespace of its own: a test
// inside it sees the pids of the sandbox only, so it cannot signal or
// ptrace a process of the host - a pid of the host is no pid of the
// namespace, and the kernel knows no such process in it.
// `--tmpfs /run` (#1470, the gate's sandboxes since #1465): `connect()` works
// on a read-only mount, so through `--ro-bind / /` a test (repository code)
// reached the host's Docker socket (root on the host for an account in the
// docker group), libvirt's, the system D-Bus, and systemd-resolved's socket,
// a DNS channel despite `--unshare-net`. Nothing the small tier runs needs
// the host's /run; the repository and the other binds come after the tmpfs,
// so a checkout under /run/user/<uid> gets a fresh mount point inside it.
// `--unshare-ipc` (#1479, the gate's sandboxes have it): without it the
// sandbox shares the host's IPC namespace, so a test reached the host
// user's System V shared-memory segments (`ipcs -m`, `shmat`) and POSIX
// message queues (`mq_open` needs no /dev/mqueue mount) and could read or
// tamper with the shared memory of the user's other processes.
// `--new-session` (#1479, as the gate's): the sandbox runs in a session of
// its own with no controlling terminal, so a test cannot push input into
// the caller's terminal with TIOCSTI where `dev.tty.legacy_tiocsti` is 1.
// Both runners also hand the child an empty stdin (a pipe closed right
// after the start) on every tier, so its stdin is never the caller's
// terminal. That covers stdin only: the medium and large tiers are
// unsandboxed by design and keep the caller's controlling terminal,
// reachable through /dev/tty.
// The home tmpfs (#1485, the gate's sandboxes since #1473): `connect()`
// works on a read-only mount, so through `--ro-bind / /` a test reached the
// sockets and FIFOs under $HOME - the .NET diagnostics sockets and debugger
// FIFOs of the host's builds in a TMPDIR under ~/.cache (local-ci, the
// nightly), the ssh and gpg agents' sockets. ~/.cache, ~/.ssh, ~/.gnupg and a
// TMPDIR under $HOME (Sy11a.Gate.SandboxHomeTmpfs) get a tmpfs each after
// the seed and before every bind, so the repository, the overlay, the run
// folders, the extra binds and the dotnet root under one of them get a fresh
// mount point inside it; each is remounted read-only after the last bind.
// A bind that is or contains a closed folder or the TMPDIR under $HOME, or
// a `--chdir` target no bind mounts back, is refused before bwrap starts
// (BuildSandboxException); so are a relative $HOME and a TMPDIR equal to
// $HOME, as the gate refuses them.
// DOTNET_EnableDiagnostics=0: no .NET process in the sandbox opens a
// diagnostics socket or debugger FIFO (coverlet instruments statically,
// no dump or trace extension runs).
// DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY is unset: an outer MTP-mode
// `dotnet test` sets it to its own cwd, and Microsoft.Testing.Platform
// creates `<it>/TestResults` there; inside the sandbox that host path is
// read-only or hidden (a cwd under ~/.cache), the test app dies before
// discovery and Stryker finds 0 tests (#1485). Without it MTP writes
// TestResults beside the test app, inside the overlay.
//
// The tests in `TestProcessRunnerTests` pin the exact sequence `check`
// produces; this builder produces the same sequence when `extraReadOnlyBinds`
// is empty, plus the home tmpfs and remounts of the host it runs on (#1485).
internal static class BubblewrapArguments
{
    public static List<string> Build(
        string repositoryRoot,
        string overlaySource,
        string bindPath,
        string workingDirectory,
        IReadOnlyList<(string Source, string Destination)> extraReadOnlyBinds,
        IReadOnlyList<string> command)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(overlaySource);
        ArgumentNullException.ThrowIfNull(bindPath);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(extraReadOnlyBinds);
        ArgumentNullException.ThrowIfNull(command);

        RequireNoEmptyEntry(extraReadOnlyBinds);
        IReadOnlyList<string> closedHome = ClosedHomeMounts();
        List<(string Source, string Destination)> readOnlyBinds = [.. extraReadOnlyBinds];
        List<string> boundPaths = [repositoryRoot, overlaySource, bindPath, .. readOnlyBinds.Select(bind => bind.Destination)];
        if (ExecutableRootBind(command, closedHome, boundPaths) is { } executableRoot)
        {
            readOnlyBinds.Add((executableRoot, executableRoot));
            boundPaths.Add(executableRoot);
        }

        IReadOnlyList<string> guardedHome = GuardedHomeMounts(closedHome);
        BuildSandboxArguments.RequireNoBindOverClosedHomeMounts([.. boundPaths, .. readOnlyBinds.Select(bind => bind.Source)], guardedHome);
        BuildSandboxArguments.RequireWorkingDirectoryBound(boundPaths, workingDirectory, [.. _seedTmpfs, .. guardedHome]);

        List<string> arguments = [];
        AddSandboxFlags(arguments);
        AddMountEach(arguments, "--tmpfs", closedHome);
        AddRepositoryBinds(arguments, repositoryRoot, overlaySource, bindPath, readOnlyBinds);
        AddMountEach(arguments, "--remount-ro", closedHome);
        AddEnvironmentFlags(arguments, workingDirectory);
        arguments.Add("--");
        arguments.AddRange(command);
        return arguments;
    }

    // The standard flags, in order (the header above says why each is there:
    // the pid namespace, since #1470 the tmpfs over the host's /run, and
    // since #1479 the IPC namespace and the session without a terminal).
    private static readonly string[] _sandboxFlags =
    [
        "--unshare-user", "--unshare-net", "--unshare-pid", "--unshare-ipc",
        "--new-session", "--die-with-parent",
        "--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc",
        "--tmpfs", "/tmp", "--tmpfs", "/run",
    ];

    // /var/run is a link to /run on every current distribution, and the
    // /run tmpfs above closes it through the link. A real /var/run folder
    // would be a second, open /run beside the closed one (the gate refuses
    // that, #1465; PR #1478 review), so the small tier closes it too.
    private static void AddSandboxFlags(List<string> arguments)
    {
        arguments.AddRange(_sandboxFlags);
        if (!Directory.Exists("/var/run") || new DirectoryInfo("/var/run").LinkTarget is not null)
        {
            return;
        }

        arguments.Add("--tmpfs");
        arguments.Add("/var/run");
    }

    private static void AddRepositoryBinds(
        List<string> arguments,
        string repositoryRoot,
        string overlaySource,
        string bindPath,
        IReadOnlyList<(string Source, string Destination)> extraReadOnlyBinds)
    {
        arguments.Add("--ro-bind");
        arguments.Add(repositoryRoot);
        arguments.Add(repositoryRoot);
        arguments.Add("--overlay-src");
        arguments.Add(overlaySource);
        arguments.Add("--tmp-overlay");
        arguments.Add(overlaySource);
        arguments.Add("--bind");
        arguments.Add(bindPath);
        arguments.Add(bindPath);
        foreach ((string source, string destination) in extraReadOnlyBinds)
        {
            arguments.Add("--ro-bind");
            arguments.Add(source);
            arguments.Add(destination);
        }
    }

    private static void AddEnvironmentFlags(List<string> arguments, string workingDirectory)
    {
        string[] environment =
        [
            "--setenv", "TMPDIR", "/tmp",
            "--setenv", "DOTNET_EnableDiagnostics", "0",
            "--setenv", "XDG_RUNTIME_DIR", "/tmp",
            "--unsetenv", "TESTINGPLATFORM_PIPE_DIRECTORY",
            "--unsetenv", "DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY",
            "--chdir", workingDirectory,
        ];
        arguments.AddRange(environment);
    }

    // The tmpfs mounts of the seed (_sandboxFlags, AddSandboxFlags): the
    // --chdir guard judges them beside the home tmpfs (#1485).
    private static readonly string[] _seedTmpfs = ["/tmp", "/run", "/var/run"];

    // #1485: what the small tier closes under $HOME, in mount order - the
    // real path of each of ~/.cache, ~/.ssh, ~/.gnupg that exists
    // (SandboxHomeTmpfs.Resolved, which refuses a folder that links out of
    // $HOME or cannot be resolved), then the run's TMPDIR when it lies under
    // $HOME and under none of them (SandboxHomeTmpfs.ClosedTempDirectory).
    // An empty, blank or relative $HOME or a TMPDIR equal to $HOME is
    // refused (RequireUsableHome, #1485 review minor 3), as the gate
    // refuses them: an empty one would close nothing.
    internal static IReadOnlyList<string> ClosedHomeMounts()
    {
        string home = Home();
        RequireUsableHome(home);
        IReadOnlyList<string> folders = SandboxHomeTmpfs.Resolved(home);
        return SandboxHomeTmpfs.ClosedTempDirectory(home) is { } temp ? [.. folders, temp] : folders;
    }

    private static void RequireNoEmptyEntry(IReadOnlyList<(string Source, string Destination)> extraReadOnlyBinds)
    {
        if (!extraReadOnlyBinds.Any(bind => string.IsNullOrEmpty(bind.Source) || string.IsNullOrEmpty(bind.Destination)))
        {
            return;
        }

        throw new ArgumentException("extraReadOnlyBinds contains an empty entry", nameof(extraReadOnlyBinds));
    }

    // #1485: the dotnet root (the folder of the command's real executable)
    // when it lies under a closed home mount and no bind covers it already:
    // the host's dotnet under ~/.cache would be hidden by the tmpfs, so it is
    // bound back read-only. Null for a bare name (resolved through PATH
    // inside), an unresolvable path, or one outside the closed folders.
    private static string? ExecutableRootBind(IReadOnlyList<string> command, IReadOnlyList<string> closedHome, IReadOnlyList<string> boundPaths)
    {
        if (command.Count is 0
            || !Path.IsPathFullyQualified(command[0])
            || PathHelper.ResolveFinal(command[0]) is not { Length: > 0 } real
            || !closedHome.Any(mount => PathHelper.EqualsOrUnder(real, mount, StringComparison.Ordinal))
            || boundPaths.SelectMany(bound => BuildSandboxArguments.SpelledAndReal(bound)).Any(bound => PathHelper.EqualsOrUnder(real, bound, StringComparison.Ordinal)))
        {
            return null;
        }

        return Path.GetDirectoryName(real);
    }

    private static void AddMountEach(List<string> arguments, string mountSwitch, IReadOnlyList<string> paths)
    {
        foreach (string path in paths)
        {
            arguments.Add(mountSwitch);
            arguments.Add(path);
        }
    }

    // The $HOME the small tier closes folders under: HOME as spelled, the
    // passwd home only when HOME is unset. GetFolderPath alone answers ""
    // for an unreadable or relative HOME, which closed nothing (#1485).
    internal static string Home() => Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // #1485 review minor 1: what the bind and --chdir guards judge - the
    // closed home mounts plus every spelling of TMPDIR (as spelled and its
    // real path) under $HOME. A TMPDIR under ~/.cache gets no tmpfs of its
    // own (the folder's hides it), so without it a bind that contains
    // TMPDIR but not ~/.cache (a dotnet root, the Stryker version folder,
    // the overlay) would mount the host's TMPDIR, with its .NET pipe and
    // diagnostics sockets, back over the tmpfs. The gate guards the same
    // (BuildSandboxArguments.ClosedHomeMounts with the closed roots).
    internal static IReadOnlyList<string> GuardedHomeMounts(IReadOnlyList<string> closedHome)
    {
        string home = Home();
        IReadOnlyList<string> temp = [.. BuildSandboxArguments.SpelledAndReal(Path.GetTempPath()).Where(spelling => SandboxHomeTmpfs.AtOrUnderHome(spelling, home))];
        return [.. closedHome, .. temp];
    }

    // #1485 review minor 3: a relative $HOME names no folder to close, and
    // a TMPDIR whose real path is the real $HOME cannot get a tmpfs without
    // hiding $HOME (SandboxHomeTmpfs.TempDirectoryIsHome, the gate's #1473
    // check and words). Both fail closed before bwrap starts.
    private static void RequireUsableHome(string home)
    {
        if (!Path.IsPathFullyQualified(home))
        {
            throw new BuildSandboxException(RelativeHomeRefusal(home));
        }

        if (PathHelper.ResolveFinal(Path.GetTempPath()) is not { Length: > 0 } resolvedTemp
            || !SandboxHomeTmpfs.TempDirectoryIsHome(resolvedTemp, home))
        {
            return;
        }

        throw new BuildSandboxException(SandboxHomeTmpfs.TempDirectoryIsHomeRefusal);
    }

    private static string RelativeHomeRefusal(string home) =>
        $"$HOME ({home}) is not an absolute path; the small-tier sandbox closes ~/.cache, ~/.ssh, ~/.gnupg and a TMPDIR under $HOME with a tmpfs and cannot find them under a relative $HOME; set HOME to an absolute path (#1485)";
}
