using System.Diagnostics;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Cli;

// Runs one Stryker process (case 0002 M4, T42 / T45). The small tier wraps
// the whole process in `bubblewrap` (lab L2) so every child Stryker starts -
// including the test hosts MTP spawns - inherits the sandbox's unshared
// namespaces. The medium tier runs Stryker directly, like `check`'s medium
// test runs. The process inherits the host environment unchanged; the
// sandboxed path inherits only what bwrap exposes (TMPDIR=/tmp, no
// TESTINGPLATFORM_PIPE_DIRECTORY). The small-tier sandbox ro-binds the
// Stryker version folder and the NuGet packages folder when the latter
// lies strictly under a folder the sandbox hides (/tmp, or, #1485,
// ~/.cache or TMPDIR, never ~/.ssh or ~/.gnupg) and is disjoint from the
// repo and per-run dir.
//
// `hardTimeout` is the per-run hard bound. When non-null, `RunAsync` caps
// it at `TestPolicy.MutateHangGuardCap`, sets up a hard-stop CTS, and
// kills the process tree if Stryker runs past the bound (R-090: the
// per-run hang guard, distinct from "Stryker exited non-zero"). When
// null, the run waits only on the cancellation token: R-093 says the
// timer job's timeout is the only bound on `mutate --full`, so no
// per-run clamp and no hard kill.
internal static class StrykerRunner
{
    private static readonly TimeSpan _hardKillGrace = TimeSpan.FromSeconds(30);
    private const int MaxLinkExpansions = 40;

    public static async Task<StrykerRunResult> RunAsync(
        StrykerRunRequest request,
        TimeSpan? hardTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        TimeSpan? effectiveTimeout = EffectiveTimeout(hardTimeout);

        // #951, #961: the run starts a resolved full path, never a bare
        // name — the small tier's bwrap the preflight probed, through the
        // same ownership check. A null path or a refused one is the step's
        // could-not-start answer, the refusal text as the detail on a
        // refusal (PrepareStart, which binds the file name; since #1485 a
        // sandbox the home tmpfs guards refuse is the same answer).
        (ProcessStartInfo? startInfo, string refused) = PrepareStart(request);
        if (startInfo is null)
        {
            return CouldNotStart(request, refused);
        }

        using Process process = new() { StartInfo = startInfo };
        DedicatedThreadProcessStarter.ProcessStartLease? lease = null;
        try
        {
            try
            {
                lease = await DedicatedThreadProcessStarter.StartAsync(process).ConfigureAwait(false);
                // A start that returned false, or a stdin close that failed (#1479: the tree killed), cannot run.
                if ((lease is null ? string.Empty : ChildProcessStartInfo.CloseStandardInput(process)) is { } startFailure)
                {
                    return CouldNotStart(request, startFailure);
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                return CouldNotStart(request, ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return CouldNotStart(request, ex.Message);
            }

            BuildProcess.OutputCapture capture = new();
            capture.Start(process);
            bool hardKilled = await WaitForExitAsync(process, effectiveTimeout, cancellationToken).ConfigureAwait(false);
            string output = await capture.DrainAsync(process, cancellationToken).ConfigureAwait(false);
            // `process.ExitCode` throws InvalidOperationException when the
            // process has not exited (the bounded wait may not have settled
            // after a hard kill on a wedged child). A kill sets `HardKilled`
            // and uses the sentinel -1; the mutate pipeline reads HardKilled
            // first and never sees the sentinel as a real exit code (R-090:
            // the per-run hang guard is a tool-failure path distinct from
            // "Stryker exited non-zero"). A null bound never hard-kills, so
            // `HardKilled` stays false (R-093).
            int exitCode = hardKilled ? -1 : process.ExitCode;
            return new StrykerRunResult(exitCode, output, hardKilled);
        }
        finally
        {
            // Releases the parked starter thread (a no-op after a start that
            // returned false or threw); spans the process's whole life here.
            lease?.Dispose();
        }
    }

    // The per-run hard bound (R-090) clamped to the policy cap: a null
    // bound stays null — R-093 says the timer job's timeout is the only
    // bound on `mutate --full`, so no per-run clamp and no hard kill.
    private static TimeSpan? EffectiveTimeout(TimeSpan? hardTimeout)
    {
        if (hardTimeout is null)
        {
            return null;
        }

        TimeSpan effective = hardTimeout.Value > TestPolicy.MutateHangGuardCap
            ? TestPolicy.MutateHangGuardCap
            : hardTimeout.Value;
        if (effective <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(hardTimeout), "hardTimeout must be positive");
        }

        return effective;
    }

    // #951, #961: the program the run starts, by resolved full path — the
    // small tier's bwrap resolved through SandboxProgramTrust with the
    // run's repository root (#951's lookup with #961's ownership check,
    // the same resolution the preflight probed), the Stryker executable
    // for every other tier. Both members null only on the small tier,
    // when no trusted PATH entry holds the bwrap; Refused carries the
    // refusal text when the ownership check refused it. The caller fails
    // closed on either.
    private static SandboxProgramResolution ResolveStartProgram(StrykerRunRequest request)
    {
        if (!string.Equals(request.Tier, "small", StringComparison.Ordinal))
        {
            return new SandboxProgramResolution(request.StrykerExecutablePath, Refused: null);
        }

        return SandboxProgramTrust.Resolve(PreflightChecks.BubblewrapExecutable, request.RepositoryRoot);
    }

    // Waits for Stryker to finish. Returns true when the tool hard-killed
    // the run: the per-run time bound elapsed, the process tree is killed,
    // and a bounded wait confirms the kill settled. A null `hardTimeout`
    // waits only on the cancellation token and never returns true.
    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan? hardTimeout, CancellationToken cancellationToken)
    {
        if (hardTimeout is null)
        {
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
            catch (OperationCanceledException)
            {
                ProcessHelpers.KillProcessTree(process);
                throw;
            }
        }

        TimeSpan bound = hardTimeout.Value;
        using CancellationTokenSource hardStop = new(bound);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, hardStop.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            return false;
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                ProcessHelpers.KillProcessTree(process);
                throw;
            }

            ProcessHelpers.KillProcessTree(process);

            // The tree kill almost always settles the process at once, but a wedged
            // child can outlast it; bound the wait so the gate cannot hang here. On
            // timeout the run is still reported as hard-killed, never thrown out.
            try
            {
                await process.WaitForExitAsync(CancellationToken.None)
                    .WaitAsync(_hardKillGrace, TimeProvider.System, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            return true;
        }
    }

    // The start info of the run, or the refusal: no trusted bwrap (#951,
    // #961), or a sandbox the home tmpfs guards refuse (#1485: a bind over a
    // closed home folder, a --chdir no bind mounts back, a NuGet packages
    // folder the tmpfs would hide and the guard cannot bind back).
    private static (ProcessStartInfo? StartInfo, string Refused) PrepareStart(StrykerRunRequest request)
    {
        SandboxProgramResolution startProgram = ResolveStartProgram(request);
        if (startProgram.Path is not { } fileName)
        {
            return (null, startProgram.Refused ?? "bubblewrap was not found on a trusted PATH entry outside the repository");
        }

        try
        {
            return (CreateStartInfo(request, fileName), string.Empty);
        }
        catch (BuildSandboxException ex)
        {
            return (null, ex.Message);
        }
    }

    // The executable to start is passed in as a resolved full path
    // (#951): the sandbox never starts by bare name, and the non-null
    // binding lives in RunAsync.
    internal static ProcessStartInfo CreateStartInfo(StrykerRunRequest request, string fileName)
    {
        bool sandboxed = string.Equals(request.Tier, "small", StringComparison.Ordinal);
        List<string> arguments = sandboxed
            ? BuildSandboxedArguments(request)
            : BuildPlainArguments(request);

        ProcessStartInfo startInfo = new(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = request.TestProjectSourceDirectory,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // #1042: strip first, so only the gate's own words follow. The run
        // has a repository root, so it takes ApplyPath (#1219): the
        // interpreter class, the MSBuild redirections in any case, and the
        // PATH filtered of the checkout's entries, so Stryker's own
        // by-name `dotnet` never comes from a PATH entry of the checkout.
        GitEnvironment.ApplyPath(startInfo, request.RepositoryRoot);
        ApplyGlibcMallocDefaults(startInfo);

        return startInfo;
    }

    private const string MallocArenaMaxName = "MALLOC_ARENA_MAX";
    private const string MmapThresholdName = "MALLOC_MMAP_THRESHOLD_";
    private const string MallocArenaMaxValue = "2";
    private const string MmapThresholdValue = "131072";

    private static readonly (string Name, string Value)[] _glibcMallocDefaults =
    [
        (MallocArenaMaxName, MallocArenaMaxValue),
        (MmapThresholdName, MmapThresholdValue),
    ];

    // #313: glibc keeps freed copies from Roslyn's PrefetchEntireImage in Stryker's long-lived test host.
    private static void ApplyGlibcMallocDefaults(ProcessStartInfo startInfo)
    {
        foreach ((string name, string value) in OperatingSystem.IsLinux() ? _glibcMallocDefaults : [])
        {
            _ = startInfo.Environment.TryAdd(name, value);
        }
    }

    private static List<string> BuildPlainArguments(StrykerRunRequest request) =>
        [.. request.StrykerArguments];

    private static List<string> BuildSandboxedArguments(StrykerRunRequest request)
    {
        List<string> command = [request.StrykerExecutablePath];
        command.AddRange(request.StrykerArguments);
        // Append the packages folder to the read-only binds only when it
        // lies strictly under a folder the sandbox hides (PackagesBindRoots)
        // and is disjoint from the repo and per-run dir; Build's closed-home
        // guard judges it like every other bind (#1485).
        List<(string Source, string Destination)> extraReadOnlyBinds =
            [(request.StrykerVersionDirectory, request.StrykerVersionDirectory)];
        (string CanonicalSource, string RawDestination)? guardedPackages = GuardNuGetPackagesBind(
            request.NuGetPackagesDirectory,
            request.RepositoryRoot,
            request.RunTempDirectory);
        if (guardedPackages is not null)
        {
            extraReadOnlyBinds.Add((guardedPackages.Value.CanonicalSource, guardedPackages.Value.RawDestination));
        }
        else
        {
            RequirePackagesNotHidden(request);
        }

        return BubblewrapArguments.Build(
            repositoryRoot: request.RepositoryRoot,
            overlaySource: request.RepositoryRoot,
            bindPath: request.RunTempDirectory,
            workingDirectory: request.TestProjectSourceDirectory,
            extraReadOnlyBinds: extraReadOnlyBinds,
            command: command);
    }

    // Returns the canonical link-resolved source and raw destination
    // when the packages folder lies strictly under a folder the sandbox
    // hides (PackagesBindRoots, #1485) and is disjoint from the repo and
    // the per-run dir.
    internal static (string CanonicalSource, string RawDestination)? GuardNuGetPackagesBind(
        string? rawPackagesDirectory,
        string repositoryRoot,
        string runTempDirectory)
    {
        if (string.IsNullOrEmpty(rawPackagesDirectory))
        {
            return null;
        }

        string? canonicalSource = CanonicalizePath(rawPackagesDirectory);
        if (canonicalSource is null || !Directory.Exists(canonicalSource))
        {
            return null;
        }

        string? canonicalRepository = CanonicalizePath(repositoryRoot);
        string? canonicalRun = CanonicalizePath(runTempDirectory);
        if (canonicalRepository is null || canonicalRun is null)
        {
            return null;
        }

        IReadOnlyList<string> bindRoots = PackagesBindRoots();
        if (!bindRoots.Any(root => IsStrictlyUnder(canonicalSource, root))
            || EqualsOrContains(canonicalSource, canonicalRepository)
            || EqualsOrContains(canonicalSource, canonicalRun))
        {
            return null;
        }

        string rawDestination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPackagesDirectory));
        string trimmedRepository = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryRoot));
        string trimmedRun = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runTempDirectory));
        if (rawDestination.Length is 0
            || !bindRoots.Any(root => IsStrictlyUnder(rawDestination, root))
            || EqualsOrContains(rawDestination, trimmedRepository)
            || EqualsOrContains(rawDestination, trimmedRun))
        {
            return null;
        }

        return (canonicalSource, rawDestination);
    }

    // Walks `path` component-wise from `/`, follows links (raw target
    // text walked component-wise so links inside targets resolve too),
    // applies `..` against the resolved path; null on loop or unresolvable parts.
    internal static string? CanonicalizePath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        string fullPath = Path.IsPathFullyQualified(path)
            ? path
            : Path.Join(Environment.CurrentDirectory, path);

        // Stack filled reversed so Pop returns components in original
        // order; link targets Push their parts back onto the same stack
        // (also reversed) so a link's components land ahead of the
        // path components still queued.
        Stack<string> queue = new(fullPath.Split('/').Reverse());
        string working = "/";
        int linkCount = 0;

        while (queue.Count > 0)
        {
            if (!TryConsumeComponent(queue.Pop(), queue, ref working, ref linkCount))
            {
                return null;
            }
        }

        return working.Length > 1 ? working.TrimEnd('/') : working;
    }

    // Processes one component: empty / `.` / `..` updates `working`;
    // a name appends it; a link splices the target's components.
    private static bool TryConsumeComponent(
        string component,
        Stack<string> queue,
        ref string working,
        ref int linkCount)
    {
        if (component is "" or ".")
        {
            return true;
        }

        if (component is "..")
        {
            if (working is not "/")
            {
                int slash = working.LastIndexOf('/', StringComparison.Ordinal);
                working = slash <= 0 ? "/" : working[..slash];
            }
            return true;
        }

        string candidate = working is "/" ? "/" + component : working + "/" + component;
        string? linkText;
        try
        {
            linkText = new FileInfo(candidate).LinkTarget;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }

        if (linkText is not null)
        {
            return TrySpliceLinkTarget(linkText, queue, ref working, ref linkCount);
        }

        if (!Directory.Exists(candidate) && !File.Exists(candidate))
        {
            return false;
        }

        working = candidate;
        return true;
    }

    // Splices a link's raw target text: absolute targets reset
    // `working` to `/`; relative targets push against the link's parent.
    private static bool TrySpliceLinkTarget(
        string linkText,
        Stack<string> queue,
        ref string working,
        ref int linkCount)
    {
        if (linkCount >= MaxLinkExpansions)
        {
            return false;
        }

        linkCount++;
        string target = linkText;
        if (target.Length is 0)
        {
            return false;
        }

        if (Path.IsPathFullyQualified(target))
        {
            working = "/";
        }

        foreach (string part in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            queue.Push(part);
        }
        return true;
    }

    // Returns true when `path` is a strict descendant of `root`.
    private static bool IsStrictlyUnder(string path, string root)
    {
        return !string.Equals(path, root, StringComparison.Ordinal)
            && path.StartsWith(root + "/", StringComparison.Ordinal);
    }

    // Returns true when `candidate` equals `other` or contains it as
    // an immediate path prefix.
    private static bool EqualsOrContains(string candidate, string other)
    {
        return string.Equals(candidate, other, StringComparison.Ordinal)
            || other.StartsWith(candidate + "/", StringComparison.Ordinal);
    }

    private static StrykerRunResult CouldNotStart(StrykerRunRequest request, string detail)
    {
        string message = $"could not start Stryker {request.StrykerExecutablePath} in {request.TestProjectSourceDirectory}";
        return new StrykerRunResult(ExitCode: -1, detail.Length is 0 ? message : $"{message}: {detail}");
    }

    // #1485: the folders a packages bind may lie strictly under - the
    // folders the sandbox would otherwise hide that a packages folder
    // plausibly lives in: /tmp (the seed's tmpfs), the closed ~/.cache (by
    // its real path, as ClosedHomeMounts names it) and every spelling of a
    // TMPDIR under $HOME (the temp part of
    // BubblewrapArguments.GuardedHomeMounts), each also spelled under $HOME
    // as written when $HOME is reached through a link. ~/.ssh and ~/.gnupg
    // are no roots (#1485 delta review): a packages folder named under them
    // would bind ssh control sockets or gpg keys back, so it is not bound
    // and RequirePackagesNotHidden refuses it. The folder is
    // the host's own NuGet configuration's (HostPackagesRoot resolves
    // it outside any repository, NUGET_PACKAGES or the user NuGet.Config),
    // the host packages root the lint and the arch tool bind read-only too
    // (#1369 S3-1). Only strictly under: a packages folder that is a closed
    // folder (~/.cache, or TMPDIR=~/.cache) is not bound back, and one that
    // contains a closed folder or TMPDIR is refused by Build's closed-home
    // guard (#1485 review minor 2).
    private static IReadOnlyList<string> PackagesBindRoots()
    {
        string home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(BubblewrapArguments.Home()));
        string? realCache = PathHelper.ResolveFinal(Path.Combine(home, ".cache")) is { Length: > 0 } cache ? Path.TrimEndingDirectorySeparator(cache) : null;
        IReadOnlyList<string> roots =
        [
            .. BubblewrapArguments.ClosedHomeMounts().Where(mount => string.Equals(mount, realCache, StringComparison.Ordinal)),
            .. BubblewrapArguments.GuardedHomeMounts([]),
        ];
        string realHome = PathHelper.ResolveFinal(home) is { Length: > 0 } resolved ? Path.TrimEndingDirectorySeparator(resolved) : home;
        IEnumerable<string> respelled = string.Equals(realHome, home, StringComparison.Ordinal)
            ? []
            : roots.Where(mount => IsStrictlyUnder(mount, realHome)).Select(mount => home + mount[realHome.Length..]);
        return ["/tmp", .. roots, .. respelled];
    }

    // #1485: a packages folder the home tmpfs hides and the guard did not
    // bind back (a closed folder itself, one under ~/.ssh or ~/.gnupg, one
    // containing the repository or the run folder, or one spelled through a
    // link outside the folders the sandbox hides) fails closed before bwrap
    // starts: Stryker's build inside would find no packages. One at or
    // under the repository or the run folder stays visible through their
    // binds.
    private static void RequirePackagesNotHidden(StrykerRunRequest request)
    {
        if (CanonicalizePath(request.NuGetPackagesDirectory ?? string.Empty) is not { } packages
            || IsAtOrUnderCanonical(packages, request.RepositoryRoot)
            || IsAtOrUnderCanonical(packages, request.RunTempDirectory)
            || BubblewrapArguments.ClosedHomeMounts().FirstOrDefault(mount => PathHelper.EqualsOrUnder(packages, mount, StringComparison.Ordinal)) is not { } closed)
        {
            return;
        }

        throw new BuildSandboxException(
            $"the NuGet packages folder {request.NuGetPackagesDirectory} lies at or under {closed}, which the small-tier sandbox closes with a tmpfs, and cannot be bound back read-only (it is a closed folder itself, lies under ~/.ssh or ~/.gnupg, contains the repository or the run folder, or is spelled through a link outside the closed folders); Stryker's build inside the sandbox would find no packages; set NUGET_PACKAGES to a folder strictly under ~/.cache or the run's TMPDIR that holds neither the repository nor the run folder, or outside ~/.cache, ~/.ssh and ~/.gnupg (#1485)");
    }

    private static bool IsAtOrUnderCanonical(string path, string root) =>
        CanonicalizePath(root) is { } canonicalRoot && PathHelper.EqualsOrUnder(path, canonicalRoot, StringComparison.Ordinal);
}
