using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate;

// The gate's build-sandbox availability probe (decision 0009). On non-Linux
// the answer is false without starting anything (the sandbox is Linux only;
// the build runs unsandboxed on other platforms, see the decision "Failure"
// section). On Linux it runs the same kind of one-shot probe as
// PreflightChecks.BubblewrapProblemAsync's probe (bwrap exists, user namespaces
// are not blocked, AppArmor is not blocking unprivileged user namespaces): a
// start failure, a nonzero exit or a 30 s timeout all return false; a caller
// cancellation is rethrown. The probe builds its argument list through
// `BuildSandboxArguments.Build` itself, so a host where any flag the real
// sandbox uses fails (missing /proc, the /run tmpfs, --new-session in a
// constrained kernel, --unshare-net where the host cannot give the build
// a network namespace of its own (#1437), ...) is correctly reported as
// having no sandbox - the probe and the build cannot drift apart on a flag.
// The probe's sandbox is no restore, so it carries the build's
// --unshare-net. Since #1438 part b the restore runs in a network
// namespace of its own (setpriv, unshare and pasta in front of bwrap,
// RestoreNetwork), so the decision also resolves setpriv, unshare and
// pasta through the same trusted lookup and ownership check as bwrap and
// probes the restore's shape under that chain
// (IsRestoreNetworkAvailableAsync); a Linux host without a trusted,
// working pasta, setpriv and unshare is refused
// (SY-SANDBOX, fail closed: the restore never falls back to the host's
// network). The bwrap to probe arrives as its resolved full path (#951): the sandbox decision resolves it
// once, before any repository code runs, and hands that one path to the
// probe, the restore and the build — the probe and the run start one
// program (the restore executes repository code that can plant a bwrap in
// what it can write outside the repository; its $HOME is read-only since
// #962, but the resolve-once rule does not depend on that). Trusted means
// outside the repository and the current directory; since #961 the
// resolution also passes SandboxProgramTrust's ownership check (the
// program and every directory of both its chains root-owned, no
// group/world-write bit), and a violation refuses the sandbox fail closed.
public static class BuildSandboxProbe
{
    // The probe's own cap (30 s). Public: a caller that starts the probe
    // itself passes this cap, so the probe's answer and the caller's cap
    // cannot drift apart.
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    // What a host needs for the restore's own network (#1438 part b), the
    // words every refusal of it ends with.
    private const string RestoreNetworkRequirement =
        "install passt for pasta (`dnf install passt` / `apt install passt`) and util-linux for setpriv and unshare";

    public static bool IsSupportedPlatform => OperatingSystem.IsLinux();

    // #972: the one full-path rule every probe here starts under. The
    // sandbox program arrives as the resolved full path of bwrap (#951);
    // a caller that hands anything else — a bare "bwrap", a relative path
    // — would have the kernel search the gate's own, unfiltered PATH for
    // it, where an entry under the current directory or the checkout could
    // supply the very program that becomes the sandbox. A path that is not
    // fully qualified is therefore no sandbox available: every probe
    // answers false (its caller's fallback), never a bare-name start.
    private static bool IsFullPath(string bubblewrapPath) => Path.IsPathFullyQualified(bubblewrapPath);

    // #951, #961: the resolution of bwrap the sandbox decision
    // (BuildSandboxStage) calls ONCE, before any repository code runs —
    // GitExecutable's trusted lookup with the run's repository root
    // (never the build working directory, which can be a run directory
    // outside the checkout), then SandboxProgramTrust's ownership check
    // on the answer — so the probe, the restore and the build can never
    // start three different programs and never start a plant. Both
    // members null when no trusted PATH entry holds bwrap; the decision
    // maps that, and a refusal, to the same SY-SANDBOX fail-closed
    // exit-2 condition as a failed probe — a refusal with the refusal
    // text as the message, under the decision's own id.
    public static SandboxProgramResolution ResolveBubblewrap(string repositoryRoot)
        => SandboxProgramTrust.Resolve(BuildSandboxArguments.BubblewrapExecutable, repositoryRoot);

    // #1369: the sandbox decision's Linux steps in the one order the
    // lint's decision (BuildSandboxStage.DecideSandboxAsync) took them and
    // sy11a-arch's restore takes them too - ResolveBubblewrap once, with
    // the run's repository root, then (#1438 part b) setpriv, unshare and
    // pasta resolved the same way, then the probe of that one resolved bwrap
    // and the probe of the restore's shape under the resolved chain - so
    // both tools refuse the same hosts with the same words. The answer is
    // the bwrap full path with the network programs, or the refusal text
    // the caller maps to SY-SANDBOX (exit 2, never retried, never answered
    // by an unsandboxed run): the ownership check's refusal, a bwrap,
    // setpriv, unshare or pasta no trusted PATH entry holds, or a probe that failed
    // (bwrap could not create the sandbox's user, PID, IPC or network
    // namespace, or the chain could not give the restore its own network).
    // Linux only: the caller decides the unsupported platform first.
    public static async Task<BubblewrapDecision> ResolveAvailableAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        SandboxProgramResolution bubblewrap = ResolveBubblewrap(repositoryRoot);
        if (bubblewrap.Refused is { } refusal)
        {
            return BubblewrapDecision.Refused(refusal);
        }

        if (bubblewrap.Path is not { } bubblewrapPath)
        {
            return BubblewrapDecision.Refused("bubblewrap is missing; on Linux the gate does not build without its sandbox (decision 0009)");
        }

        if (!TryResolveRestoreNetwork(repositoryRoot, out RestoreNetworkPrograms? network, out string? networkRefusal))
        {
            return BubblewrapDecision.Refused(networkRefusal);
        }

        if (!await IsAvailableAsync(bubblewrapPath, ProbeTimeout, cancellationToken).ConfigureAwait(false))
        {
            return BubblewrapDecision.Refused("bubblewrap is missing or cannot create the sandbox's namespaces (user, PID, IPC, network); on Linux the gate does not build without its sandbox (decision 0009)");
        }

        if (await RestoreNetworkProbeRefusalAsync(bubblewrapPath, network, ProbeTimeout, cancellationToken).ConfigureAwait(false) is { } chainRefusal)
        {
            return BubblewrapDecision.Refused(chainRefusal);
        }

        return BubblewrapDecision.Available(bubblewrapPath, network);
    }

    // #1438 part b: setpriv, unshare and pasta, resolved exactly as bwrap
    // is (ResolveBubblewrap: the trusted PATH entries with the run's
    // repository root, then SandboxProgramTrust's ownership check) and in
    // the same decision, before any repository code runs, so the restore
    // starts the very programs the decision checked. The ownership
    // check's refusal is kept intact inside the answer, with the refused
    // program named in front and the install hint after it (the trust
    // refusal names only the path); a program no trusted PATH entry holds
    // is a refusal naming the package that supplies it - the restore never
    // runs without its own network. The programs are judged in the
    // chain's order (setpriv, unshare, pasta), the first refused one named.
    public static bool TryResolveRestoreNetwork(
        string repositoryRoot,
        [NotNullWhen(true)] out RestoreNetworkPrograms? programs,
        [NotNullWhen(false)] out string? refusal)
    {
        SandboxProgramResolution setpriv = SandboxProgramTrust.Resolve(BuildSandboxArguments.SetprivExecutable, repositoryRoot);
        SandboxProgramResolution unshare = SandboxProgramTrust.Resolve(BuildSandboxArguments.UnshareExecutable, repositoryRoot);
        SandboxProgramResolution pasta = SandboxProgramTrust.Resolve(BuildSandboxArguments.PastaExecutable, repositoryRoot);
        if (setpriv.Path is { } setprivPath && unshare.Path is { } unsharePath && pasta.Path is { } pastaPath)
        {
            programs = new RestoreNetworkPrograms(setprivPath, unsharePath, pastaPath);
            refusal = null;
            return true;
        }

        programs = null;
        (string Program, SandboxProgramResolution Resolution)[] chain =
        [
            (BuildSandboxArguments.SetprivExecutable, setpriv),
            (BuildSandboxArguments.UnshareExecutable, unshare),
            (BuildSandboxArguments.PastaExecutable, pasta),
        ];
        (string refused, SandboxProgramResolution resolution) = Array.Find(chain, program => program.Resolution.Path is null);
        refusal = resolution.Refused is { } trustRefusal
            ? $"{refused} (the restores' network program, #1438): {trustRefusal}; {RestoreNetworkRequirement}"
            : $"{refused} is missing; the restore sandbox needs it for a network namespace of its own, and on Linux the gate does not restore without it (decision 0009, #1438): {RestoreNetworkRequirement}";
        return false;
    }

    // The probes' inner `true` (#951): the fixed candidates /usr/bin/true
    // then /bin/true — the first that exists — never a PATH lookup, whose
    // entry under the probe's own tmpfs mounts (/tmp, /run) would make
    // the probe fail on a host with a perfectly good `true`. Neither
    // candidate existing is null, and the probe answers false. Shared with
    // the test tool's PreflightChecks: both probe sandboxes bind the whole
    // root, so the fixed path is visible inside.
    public static string? ResolveTrueExecutable()
    {
        if (File.Exists("/usr/bin/true"))
        {
            return "/usr/bin/true";
        }

        return File.Exists("/bin/true") ? "/bin/true" : null;
    }

    // `bubblewrapPath` is the resolved full path of bwrap — the one the
    // sandbox decision resolved with the run's repository root BEFORE any
    // repository code runs (#951). The probe never resolves a program
    // itself: it starts exactly the path it is given, the same path the
    // restore and the build start later, so the probe and the run cannot
    // drift apart on the program either. A bwrap that fails to start, exits
    // nonzero or times out is no sandbox available — the caller reports it
    // as such. Since #972 the path must be FULLY QUALIFIED: anything else
    // (a bare "bwrap", a relative one) would make the kernel search the
    // gate's own, unfiltered PATH for the sandbox program, and an entry
    // under the checkout would then BE the sandbox. IsFullPath answers the
    // rule for this probe and the two synchronous ones below: the answer
    // is no sandbox available (false), never a bare-name start.
    //
    // The cap is the caller's (#1222): the rows give the probe a cap of
    // milliseconds instead of its own 30 s; a caller with no cap of its own
    // passes ProbeTimeout.
    public static async Task<bool> IsAvailableAsync(string bubblewrapPath, TimeSpan probeCap, CancellationToken cancellationToken)
    {
        if (!IsSupportedPlatform || !IsFullPath(bubblewrapPath))
        {
            return false;
        }

        // Builds the probe start info and runs it: start failure -> false;
        // the cap -> false; caller cancellation -> rethrow; exit 0 -> true;
        // anything else -> false. The argument list comes from
        // `BuildSandboxArguments.Build` with an empty bind list and the fixed
        // `true` as the inner command, so the probe exercises exactly the flags
        // the real sandbox opens with. The inner `true` runs by its fixed full
        // path (#951): bwrap's execvp would search the inherited, unfiltered
        // host PATH, where an entry under the probe's own tmpfs mounts could
        // supply its own `true`. The probe sandbox binds the whole root
        // (`--dev-bind / /`), so the fixed path is visible inside.
        string? truePath = ResolveTrueExecutable();
        if (truePath is null)
        {
            return false;
        }

        ProcessStartInfo startInfo = ProbeStartInfo(
            bubblewrapPath,
            BuildSandboxArguments.Build(new BuildSandbox([], [], bubblewrapPath), "/", truePath, []));

        using Process process = new() { StartInfo = startInfo };
        if (!TryStart(process))
        {
            return false;
        }

        return await WaitForProbeExitAsync(process, probeCap, cancellationToken).ConfigureAwait(false);
    }

    // #1438 part b: the restore's shape under the resolved chain - the
    // setpriv and unshare anchor and pasta in front of bwrap, bwrap without
    // --unshare-net, the host user's ids mapped back and every capability
    // dropped, and a probe-owned resolv.conf bound over
    // /etc/resolv.conf - built by the very builders the restore uses
    // (BuildSandboxArguments.Build and Command) and running the fixed
    // `true`. The answers are IsAvailableAsync's: exit 0 is the only yes;
    // a start failure, a nonzero exit (an unshare that cannot make the
    // anchor's namespaces, pasta that cannot make its own, setpriv or
    // unshare that cannot exec the next program, a bwrap that cannot run)
    // or the cap is no; a caller cancellation is rethrown. The resolv.conf
    // lives in a directory of the probe's own, deleted when the probe ends.
    public static async Task<bool> IsRestoreNetworkAvailableAsync(
        string bubblewrapPath,
        RestoreNetworkPrograms programs,
        TimeSpan probeCap,
        CancellationToken cancellationToken)
        => await RestoreNetworkProbeRefusalAsync(bubblewrapPath, programs, probeCap, cancellationToken).ConfigureAwait(false) is null;

    // The same probe with its cause (#1438 part b): null when the chain
    // answered exit 0, else the refusal the decision reports (SY-SANDBOX,
    // fail closed either way). The two causes are told apart, so a host
    // is not told to install passt for what is not pasta's: the probe's
    // own folder (the temp folder missing, a file, unwritable - the probe
    // never got to start anything; ProbeFolderRefusal), or the chain
    // itself, which did not start or did not answer - setpriv, unshare,
    // pasta and bwrap together, since the exit alone does not say which of
    // them failed (ChainRefusal).
    public static async Task<string?> RestoreNetworkProbeRefusalAsync(
        string bubblewrapPath,
        RestoreNetworkPrograms programs,
        TimeSpan probeCap,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(programs);
        string? truePath = ResolveTrueExecutable();
        if (!IsSupportedPlatform || !IsFullPath(bubblewrapPath) || !AreFullPaths(programs) || truePath is null)
        {
            return ChainRefusal;
        }

        DirectoryInfo? directory = CreateProbeDirectory(out string? folderFailure);
        if (directory is null)
        {
            return ProbeFolderRefusal(folderFailure);
        }

        try
        {
            RestoreNetwork network;
            try
            {
                network = RestoreNetwork.Prepare(programs, directory.FullName);
            }
            catch (BuildSandboxException ex)
            {
                return ProbeFolderRefusal(ex.InnerException?.Message ?? ex.Message);
            }

            BuildSandbox sandbox = new([], [], bubblewrapPath, OwnNetwork: network);
            return await RunChainProbeAsync(sandbox, truePath, probeCap, cancellationToken).ConfigureAwait(false) ? null : ChainRefusal;
        }
        finally
        {
            DeleteProbeDirectory(directory);
        }
    }

    // The chain probe's refusal (#1438 part b): the chain as a whole, with
    // the hint for the two programs the gate added in front of bwrap.
    private const string ChainRefusal =
        "the restore's sandbox chain (setpriv, unshare, pasta and bwrap) did not start or did not answer its probe; on Linux the gate does not restore without a network namespace of its own (decision 0009, #1438): "
        + RestoreNetworkRequirement;

    // The probe folder's refusal (#1438 part b): the temp folder the probe
    // could not prepare its folder under, and the file system's reason.
    private static string ProbeFolderRefusal(string? reason)
        => $"the restore network probe cannot prepare its folder under the temp folder {Path.GetTempPath()}: {reason} (decision 0009, #1438)";

    // One run of the chain probe: the argument list from the restore's own
    // builders, started and waited like IsAvailableAsync's probe. An
    // argument build that refuses is no, never a throw.
    private static async Task<bool> RunChainProbeAsync(BuildSandbox sandbox, string truePath, TimeSpan probeCap, CancellationToken cancellationToken)
    {
        string program;
        IReadOnlyList<string> arguments;
        try
        {
            (program, arguments) = BuildSandboxArguments.Command(sandbox, BuildSandboxArguments.Build(sandbox, "/", truePath, []));
        }
        catch (BuildSandboxException)
        {
            return false;
        }

        using Process process = new() { StartInfo = ProbeStartInfo(program, arguments) };
        if (!TryStart(process))
        {
            return false;
        }

        return await WaitForProbeExitAsync(process, probeCap, cancellationToken).ConfigureAwait(false);
    }

    // #972's full-path rule for the chain in front of bwrap: setpriv is
    // the program a probe starts, and unshare and pasta the ones the chain
    // execs.
    private static bool AreFullPaths(RestoreNetworkPrograms programs)
        => IsFullPath(programs.SetprivPath) && IsFullPath(programs.UnsharePath) && IsFullPath(programs.PastaPath);

    // The probe's own directory for its resolv.conf (#1438 part b): a
    // fresh temp directory, null when none can be created, with the file
    // system's reason (the probe answers no, naming it).
    private static DirectoryInfo? CreateProbeDirectory(out string? failure)
    {
        try
        {
            failure = null;
            return Directory.CreateTempSubdirectory("sy11a-restore-network-probe-");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure = ex.Message;
            return null;
        }
    }

    // Best effort: a probe directory that cannot be removed holds one
    // resolv.conf and changes no answer.
    private static void DeleteProbeDirectory(DirectoryInfo directory)
    {
        try
        {
            directory.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // The probes' start info: both pipes redirected (the drains read them),
    // no shell, no window; the arguments one entry each, verbatim - a value
    // can never be split or turned into an extra switch.
    private static ProcessStartInfo ProbeStartInfo(string executable, IReadOnlyList<string> arguments)
    {
        ProcessStartInfo startInfo = new(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // The probe runs host bwrap (and `true` under it) before any sandbox
        // exists, with the gate's whole environment: the interpreter class
        // (a planted LD_PRELOAD, say) goes (#1042).
        GitEnvironment.StripInterpreter(startInfo);
        return startInfo;
    }

    private static bool TryStart(Process process)
    {
        try
        {
            return process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // Drains the probe's streams, waits for it to exit (with the 30 s cap),
    // and returns true only on exit 0. A timeout kills the probe and
    // returns false; a caller cancellation is rethrown. The drains start
    // before the wait and run under the same cap and the caller's token
    // as the wait itself (the #1065 mount-probe shape, RunProbe below): a
    // probe that exits while a grandchild still holds its pipes is
    // answered by the cap or the caller's cancellation, never an
    // unbounded join of a read that waits for an end-of-file no one sends.
    private static async Task<bool> WaitForProbeExitAsync(Process process, TimeSpan probeCap, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = new(probeCap);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            return process.ExitCode is 0;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return false;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    // The minimum bubblewrap the warm http-cache overlay needs (R2', #1033):
    // 0.11.0 is the version that added --overlay-src/--tmp-overlay. The
    // gate is probed for the support ONCE per run, against the SAME
    // resolved bwrap path the sandbox decision carries (#951) - never a
    // fresh lookup, so the gate and the sandbox cannot drift apart on the
    // program.
    internal static Version TmpOverlayMinimumVersion { get; } = new(0, 11, 0);

    // The version half of the R2' gate: the resolved bwrap's `--version`
    // line ("Bubble wrap 0.11.0"), parsed by trying each whitespace-
    // separated token. A start failure, a nonzero exit, the 30 s timeout or
    // an unparseable line all answer false - the caller falls back to the
    // empty http-cache throwaway, never a failed sandbox.
    public static bool SupportsTmpOverlay(string bubblewrapPath)
    {
        if (!IsSupportedPlatform || !IsFullPath(bubblewrapPath))
        {
            return false;
        }

        try
        {
            (string stdout, _, int exitCode, Exception? drainFailure) = RunProbe(bubblewrapPath, ["--version"]);
            if (drainFailure is not null || exitCode is not 0)
            {
                return false;
            }

            foreach (string token in stdout.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (Version.TryParse(token, out Version? version))
                {
                    return version >= TmpOverlayMinimumVersion;
                }
            }

            return false;
        }

        // Never-throw (R2'): every failure of the gate answers false - the
        // caller takes the EMPTY fallback throwaway. PrepareWarmHttpCache's
        // own catch maps only the file system's kinds to the SY-SANDBOX
        // condition, so an exception escaping here would be a raw crash
        // where the ruling promises the fallback; the probe answers, it
        // never throws. (No cancellation token exists on this synchronous
        // path, so an OperationCanceledException stays outside the answer.)
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    // The mount half of the R2' gate ("the overlay mount fails at setup"):
    // one throwaway sandbox that stacks the overlay pair on the given
    // directory - the real http-cache the run would stack it on - and runs
    // the fixed `true` (#951, no PATH lookup). The argument list comes from
    // `BuildSandboxArguments.Build`, with the overlay riding the SAME
    // channel and stage position the real restore mounts it through (the
    // `RestoreHome.HttpCacheOverlay` field, `ThrowawayBinds`,
    // `HttpCacheOverlayEntries`) and the read-only real $HOME it really
    // nests inside - never a hand-written flag list that could drift from
    // the real mount (the same drift-rule as the sandbox probe above: the
    // probe exercises exactly the flags the real mount uses, the closed
    // base shape with `--die-with-parent`, `--proc`, the tmpfs closes and
    // the read-only $HOME included). Exit 0 is the only yes; a start
    // failure, a nonzero exit or the 30 s cap (a mount the kernel or
    // the host bwrap cannot perform) all answer false, and the caller
    // falls back to the empty throwaway. The probe writes nothing: the
    // tmpfs upper layer dies with the probe sandbox.
    //
    // `home` is the $HOME the probe binds: the plan's own resolved string
    // (full-pathed, trimmed), so the probe's read-only bind is the very
    // bind the real restore mounts. A direct caller with no home of its
    // own falls back to the ambient HOME, and a $HOME that is unset
    // answers no (the fallback) - a probe without the bind would test a
    // shape the real mount does not run and could answer yes without ever
    // mounting the overlay.
    //
    // `network` (#1438 part b) is the decision's restore network programs:
    // the overlay is the restore's mount, so the probe runs under the
    // restore's chain (setpriv, unshare and pasta in front of bwrap, a probe-owned
    // resolv.conf). A caller with none (null) probes the plain sandbox,
    // --unshare-net.
    public static bool TmpOverlayProbeSucceeds(string bubblewrapPath, string overlayDirectory, string? home = null, RestoreNetworkPrograms? network = null)
    {
        if (!IsSupportedPlatform || !IsFullPath(bubblewrapPath) || (network is not null && !AreFullPaths(network)))
        {
            return false;
        }

        try
        {
            return ProbeTmpOverlayMount(bubblewrapPath, overlayDirectory, home, network);
        }

        // Never-throw (R2', #1065): like SupportsTmpOverlay, EVERY failure of
        // the gate answers false - the EMPTY fallback - never a throw. An
        // argument build that refuses (a $HOME gone since the plan's
        // ResolveHome or one whose real path cannot be resolved, #1456, an
        // overlay pair that is not an identity mount) is a no, exactly like a
        // failed mount; the real restore's own Build later fails closed
        // (SY-SANDBOX) on the same condition. (No cancellation token exists
        // on this synchronous path, so an OperationCanceledException stays
        // outside the answer.)
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    // The mount probe's body, extracted only for the MA0051 line budget:
    // it can throw (BuildSandboxArguments.Build refuses a $HOME it cannot
    // resolve), and the never-throw wrapper above turns that into the
    // gate's no, never a yes: the fixed
    // `true`, the real $HOME, and the argument list from
    // `BuildSandboxArguments.Build` with the overlay riding the
    // RestoreHome.HttpCacheOverlay channel.
    private static bool ProbeTmpOverlayMount(string bubblewrapPath, string overlayDirectory, string? home, RestoreNetworkPrograms? network)
    {
        string? truePath = ResolveTrueExecutable();
        if (truePath is null)
        {
            return false;
        }

        // The overlay mounts inside the read-only real $HOME bind, so the
        // probe carries the SAME $HOME the plan resolved - the very
        // string the real restore binds, not a second spelling of it; a
        // $HOME that is unset answers no (the fallback) - a probe without
        // the bind would test a shape the real mount does not run and
        // could answer yes without ever mounting the overlay. A direct
        // caller with no plan home of its own (null) falls back to the
        // ambient HOME, the way the probe always read it.
        string boundHome = home ?? Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(boundHome))
        {
            return false;
        }

        BuildSandbox sandbox = new(
            [],
            [],
            bubblewrapPath,
            RestoreHome: new RestoreHome(
                boundHome,
                [],
                HttpCacheOverlay: new ThrowawayBind(overlayDirectory, overlayDirectory)));
        if (network is null)
        {
            return RunSandboxProbe(sandbox, truePath);
        }

        // The overlay is the restore's mount, so the probe runs the
        // restore's shape: its own network under the pasta chain (#1438
        // part b), as the restore that mounts it. Prepare's refusal is a
        // throw the never-throw wrapper answers as no.
        DirectoryInfo? directory = CreateProbeDirectory(out _);
        if (directory is null)
        {
            return false;
        }

        try
        {
            return RunSandboxProbe(sandbox with { OwnNetwork = RestoreNetwork.Prepare(network, directory.FullName) }, truePath);
        }
        finally
        {
            DeleteProbeDirectory(directory);
        }
    }

    // One synchronous probe of a sandbox running the fixed `true`, started
    // the way BuildProcess starts it (BuildSandboxArguments.Command): bwrap
    // alone, or the restore's chain in front of it.
    private static bool RunSandboxProbe(BuildSandbox sandbox, string truePath)
    {
        (string program, IReadOnlyList<string> arguments) = BuildSandboxArguments.Command(
            sandbox,
            BuildSandboxArguments.Build(sandbox, "/", truePath, []));
        (_, _, int exitCode, Exception? drainFailure) = RunProbe(program, arguments);
        return drainFailure is null && exitCode is 0;
    }

    // The synchronous probe run both R2' gates share - the house pattern of
    // TrustedFind.Run joined to the async probes' wait shape
    // above: both stream drains START before the wait and are joined only
    // AFTER it, and no pipe read ever runs on the caller's thread, so a
    // wedged probe that never closes its stdout is answered by the cap,
    // never blocked on forever. The wait itself is the capped Process.
    // WaitForExit with the kill (the synchronous twin of the async probes'
    // capped WaitForExitAsync + kill), and the drains' JOIN after it shares
    // the one cap - each event is waited on with only the time the cap has
    // left (the house's bounded-wait shape, DotnetListing's
    // deadline-covering-join) - so a probe whose pipes stay open past the
    // kill (a grandchild holding them, an uninterruptible process) is
    // answered by the cap too, never an unbounded wait. A timed-out probe
    // dies with its tree: after a successful kill WaitForExitWithinCap
    // returns true and the answer is the kill's exit code - or -1 from the
    // output timeout when the joins get 0 ms - never the "did not exit" -1
    // (that one only a probe even the kill cannot end gets), a faulted drain
    // comes back as the tuple's DrainFailure, and every failure is an
    // answer for the caller to judge (false, the EMPTY fallback) - never
    // an exception out of this method. RestoreHome runs on the synchronous
    // plan path, so these probes join without awaiting anything.
    //
    // Lifetime note on the abandoned drains (the `if (!exited)` early
    // return and each drain's `finally` `Set()` below): either early
    // return strands a drain that never closed, and the abandoned
    // DrainAsync can then call `Set()` while or after the `using`s
    // dispose the ManualResetEventSlim and the Process, and
    // ManualResetEventSlim is not documented Dispose/Set-safe. That is
    // the DotnetListing house shape, harmless in practice - the task is
    // discarded, and the ObjectDisposedException the abandoned reader
    // hits is caught in DrainAsync - noted for the house fix if one is
    // ever made.
    private static (string Stdout, string Stderr, int ExitCode, Exception? DrainFailure) RunProbe(string executable, IReadOnlyList<string> arguments)
    {
        string[] outputs = new string[2];
        Exception? drainFailure = null;
        using ManualResetEventSlim stdoutDrained = new(initialState: false);
        using ManualResetEventSlim stderrDrained = new(initialState: false);
        using Process process = new() { StartInfo = ProbeStartInfo(executable, arguments) };
        if (!TryStart(process))
        {
            return (string.Empty, string.Empty, -1, new InvalidOperationException("the probe process did not start"));
        }

        // Both drains start before the wait and are joined after it; each
        // join is bounded by the time the ONE 30 s cap has left (the
        // house's bounded-wait shape, DotnetListing's
        // deadline-covering-join), so a probe stuck where the kill cannot
        // end it - a grandchild holding the pipes, an uninterruptible
        // process past the tree kill - is answered by the cap, never an
        // unbounded wait. On the cap's own timeout path nothing is left
        // for the joins (the answer is already false there), and the
        // abandoned drains follow the house lifetime (DotnetListing.
        // Collect): the event is set in `finally`, and disposing the
        // process disposes the abandoned reader.
        Stopwatch clock = Stopwatch.StartNew();
        _ = DrainAsync(standardOutput: true);
        _ = DrainAsync(standardOutput: false);
        bool exited = WaitForExitWithinCap(process);
        bool stdoutClosed = stdoutDrained.Wait(CapMillisecondsLeft(clock), CancellationToken.None);
        bool stderrClosed = stderrDrained.Wait(CapMillisecondsLeft(clock), CancellationToken.None);
        if (!exited)
        {
            return (string.Empty, string.Empty, -1, new TimeoutException("the probe did not exit within the 30 s cap"));
        }

        return stdoutClosed && stderrClosed
            ? (outputs[0], outputs[1], process.ExitCode, drainFailure)
            : (string.Empty, string.Empty, -1, new TimeoutException("the probe's output did not close within the 30 s cap"));

        // One drain of the synchronous probe, picked by `standardOutput`:
        // reads its stream to EOF and releases the caller's join (the same
        // shape as TrustedFind.Run); a faulted drain is the
        // tuple's DrainFailure, never a throw.
        async Task DrainAsync(bool standardOutput)
        {
            ManualResetEventSlim drained = standardOutput ? stdoutDrained : stderrDrained;
            try
            {
                TextReader reader = standardOutput ? process.StandardOutput : process.StandardError;
                outputs[standardOutput ? 0 : 1] = await reader.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                drainFailure = ex;
            }
            finally
            {
                drained.Set();
            }
        }
    }

    // The 30 s wait of the synchronous probe: on a timeout the probe dies
    // with its tree and the caller answers "no support" - the same cap the
    // asynchronous probes above apply.
    private static bool WaitForExitWithinCap(Process process)
    {
        if (process.WaitForExit((int)ProbeTimeout.TotalMilliseconds))
        {
            return true;
        }

        TryKill(process);
        return process.WaitForExit((int)ProbeTimeout.TotalMilliseconds);
    }

    // The cap's time left, clamped the way `WaitForExit` takes it (the
    // DotnetListing shape): zero once the cap is spent, so the drain joins
    // can never outlive the one deadline the probe lives under.
    private static int CapMillisecondsLeft(Stopwatch clock)
        => (int)Math.Clamp((ProbeTimeout - clock.Elapsed).TotalMilliseconds, 0, int.MaxValue);
}
