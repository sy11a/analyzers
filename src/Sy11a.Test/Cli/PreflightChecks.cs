using System.Diagnostics;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Test.Cli;

// The preflight checks that must pass before anything is built or run
// (R-063): bubblewrap for the small tier, Docker for medium and large, the
// Playwright browsers for a Playwright large project.
internal static class PreflightChecks
{
    // The sandbox executable's NAME (#951), the one handed to
    // SandboxProgramTrust.Resolve — never to a ProcessStartInfo, which
    // would search the gate's own PATH (bwrap is a plain command, no
    // bundle path).
    public const string BubblewrapExecutable = "bwrap";

    // The probe reads no docker context (#1219, ruling 4): a daemon that
    // only a context of the user's config names (DOCKER_CONTEXT, or the
    // config's currentContext) is not reached, so the message names them.
    public const string DockerNotReachableMessage =
        "Docker is not reachable: start the Docker daemon or set DOCKER_HOST"
        + " (the preflight reads no Docker context: a daemon that only DOCKER_CONTEXT or the currentContext"
        + " of the Docker config names needs its endpoint in DOCKER_HOST)";

    // The empty Docker config directory of the probe could not be made
    // (#1219): the preflight cannot run `docker info` without it, so it
    // fails closed under the callers' SYT-PREFLIGHT, with the reason.
    public const string DockerConfigDirectoryMessage =
        "the Docker preflight could not create its empty Docker config directory under the temp directory";

    public const string PlaywrightNotInstalledMessage =
        "Playwright browsers are not installed: run `pwsh bin/.../playwright.ps1 install` (or `playwright install`)";

    public const string BubblewrapNotAvailableMessage =
        "bubblewrap cannot start a sandbox for the small tier: install bubblewrap 0.10 or later"
        + " (apt install bubblewrap / dnf install bubblewrap); on Ubuntu 24.04 and later also run"
        + " sudo sysctl -w kernel.apparmor_restrict_unprivileged_userns=0";

    // The probe's own cap: 30 s for the real probes.
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    // Runs one probe to completion: true only on exit 0; false on a start failure,
    // a nonzero exit or the cap; a caller cancellation rethrows.
    // Internal: the busy-file and drain rows run it with a fake program.
    // The cap seam (#1222): the real probes pass ProbeTimeout; the rows give the probe a cap of milliseconds instead.
    // The drains after the exit run under the cap and the caller's token, never CancellationToken.None: a probe that
    // exits while a grandchild still holds its pipes is a failed probe once the cap fires.
    internal static async Task<bool> ProbeSucceedsAsync(ProcessStartInfo startInfo, TimeSpan probeCap, CancellationToken cancellationToken)
    {
        // The shared busy-file retry (#1222): an ETXTBSY start is tried again a
        // bounded number of times, each attempt a fresh Process.
        Process? started;
        try
        {
            started = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (started is null)
        {
            return false;
        }

        using Process process = started;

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
            ProcessHelpers.KillProcessTree(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return false;
        }
    }

    // Small tests run in a bubblewrap sandbox (R-071): `bwrap --unshare-user
    // --unshare-net --ro-bind / / --overlay-src /usr --tmp-overlay /usr
    // /usr/bin/true` must exit 0 within 30 s. The --ro-bind / / is required:
    // without a file system the sandbox fails every exec ("execvp true: No
    // such file or directory"), which would report an installed bwrap as
    // broken; it also makes the fixed full path of `true` visible inside the
    // probe sandbox. The overlay
    // probe exercises the tmp-overlay support the sandboxed small run needs for
    // coverlet's in-place instrumentation (R-064): a host whose bubblewrap is too
    // old for it must fail here, not run small tests without coverage. A start
    // failure (not installed), a nonzero exit (user namespaces blocked, e.g.
    // AppArmor on Ubuntu 24.04) and the timeout all count as unavailable. bwrap
    // is resolved through SandboxProgramTrust (#951's lookup, #961's ownership
    // check) with the repository root — the same resolution
    // TestProcessRunner and StrykerRunner start the runs' bwrap with. Null is
    // available; a problem comes back as its message: the refusal text when
    // the ownership check refused the resolved bwrap (a plant in a
    // user-writable directory — the callers report it under the preflight's
    // own id), else BubblewrapNotAvailableMessage when
    // no trusted PATH entry holds bwrap or the probe fails. The inner `true`
    // is no PATH lookup (#951): it is the fixed /usr/bin/true, else
    // /bin/true — the first that exists, through
    // BuildSandboxProbe.ResolveTrueExecutable — for a PATH entry under the
    // probe's own tmpfs mounts (/tmp, /run/user) would make the probe fail
    // on a host with a perfectly good `true`; neither existing is
    // unavailable as well.
    public static async Task<string?> BubblewrapProblemAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        SandboxProgramResolution resolution = SandboxProgramTrust.Resolve(BubblewrapExecutable, repositoryRoot);
        if (resolution.Refused is { } refusal)
        {
            return refusal;
        }

        if (resolution.Path is not { } bubblewrapPath)
        {
            return BubblewrapNotAvailableMessage;
        }

        string? truePath = BuildSandboxProbe.ResolveTrueExecutable();
        if (truePath is null)
        {
            return BubblewrapNotAvailableMessage;
        }

        bool succeeded = await ProbeSucceedsAsync(BubblewrapProbeStartInfo(bubblewrapPath, truePath), ProbeTimeout, cancellationToken).ConfigureAwait(false);
        return succeeded ? null : BubblewrapNotAvailableMessage;
    }

    // The probe start info: it starts exactly the resolved full path handed
    // in (#951, #961) — the same path the sandboxed run starts — never a
    // bare name the gate's own PATH would search.
    internal static ProcessStartInfo BubblewrapProbeStartInfo(string bubblewrapPath, string truePath)
    {
        ProcessStartInfo startInfo = new(bubblewrapPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("--unshare-user");
        startInfo.ArgumentList.Add("--unshare-net");
        startInfo.ArgumentList.Add("--ro-bind");
        startInfo.ArgumentList.Add("/");
        startInfo.ArgumentList.Add("/");
        startInfo.ArgumentList.Add("--overlay-src");
        startInfo.ArgumentList.Add("/usr");
        startInfo.ArgumentList.Add("--tmp-overlay");
        startInfo.ArgumentList.Add("/usr");
        startInfo.ArgumentList.Add(truePath);
        GitEnvironment.StripInterpreter(startInfo);
        return startInfo;
    }

    // The seam of the docker preflight: a test may answer DockerProblemAsync itself, so a row that only needs the
    // preflight to pass starts no docker of the host (a small test may not touch the PATH, and the host may have no
    // docker at all). PRODUCTION NEVER SETS IT: it is null there, always, and the real resolution and probe run. A TEST
    // THAT SETS IT MUST SET IT BACK TO NULL WHEN IT ENDS: the seam is static, like SandboxProgramTrust.OwnershipRead.
    internal static Func<string, CancellationToken, Task<string?>>? DockerProblemSeam { get; set; }

    // Medium and large tests use containers: `docker info` must answer within 30 s.
    // The answer carries its reason (#979): null when `docker info` answered;
    // #961's refusal text when the ownership check refused the resolved docker
    // (a plant in a user-writable directory: a fake docker would answer
    // `docker info` itself and then run the medium and large tiers' container
    // commands unsandboxed while the gate reports them as containerized - the
    // bwrap plant's class); else DockerNotReachableMessage (no trusted PATH
    // entry holds docker, or `docker info` fails - the SYT-PREFLIGHT exit-2
    // answer of the callers, not a tolerated failure). docker is resolved
    // through SandboxProgramTrust.Resolve with the repository root (#951,
    // #979). The child does NOT inherit the gate's own PATH (#972): it runs
    // with the filtered one every gate child gets - GitEnvironment.ApplyPath
    // of the repository root (#921, #951); DOCKER_HOST stays inherited.
    // DOCKER_CONFIG does not (#1042): `docker info` starts every CLI plugin
    // binary of <config>/cli-plugins, by default the user-writable
    // ~/.docker/cli-plugins, so the probe runs with a DOCKER_CONFIG naming an
    // empty directory the gate creates under its own temp and removes after;
    // no user plugin is loaded, and the daemon-reachable meaning of the probe
    // stays (a docker context kept in the user's config is not read: the probe
    // asks the daemon DOCKER_HOST or the default socket names).
    public static async Task<string?> DockerProblemAsync(string repositoryRoot, CancellationToken cancellationToken)
    {
        if (DockerProblemSeam is { } seam)
        {
            return await seam(repositoryRoot, cancellationToken).ConfigureAwait(false);
        }

        SandboxProgramResolution resolution = SandboxProgramTrust.Resolve("docker", repositoryRoot, "docker executable");
        if (resolution.Refused is { } refusal)
        {
            return refusal;
        }

        if (resolution.Path is not { } dockerPath)
        {
            return DockerNotReachableMessage;
        }

        ProcessStartInfo startInfo = new(dockerPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("info");
        GitEnvironment.ApplyPath(startInfo, repositoryRoot);
        DirectoryInfo emptyConfig;
        try
        {
            emptyConfig = Directory.CreateTempSubdirectory("sy11a-docker-config-");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DockerConfigDirectoryMessage + ": " + ex.Message;
        }

        try
        {
            startInfo.Environment["DOCKER_CONFIG"] = emptyConfig.FullName;
            bool reachable = await ProbeSucceedsAsync(startInfo, ProbeTimeout, cancellationToken).ConfigureAwait(false);
            return reachable ? null : DockerNotReachableMessage;
        }
        finally
        {
            DeleteBestEffort(emptyConfig);
        }
    }

    // The empty config directory goes after the probe, best effort
    // (#1219): a directory the probe's docker left undeletable is a leak
    // under the temp directory, not a failure of the preflight, whose
    // answer is already decided.
    private static void DeleteBestEffort(DirectoryInfo directory)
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

    // A large project that references Playwright (detected by Microsoft.Playwright.dll
    // next to the built executable) needs its browsers: $PLAYWRIGHT_BROWSERS_PATH,
    // else ~/.cache/ms-playwright, must contain at least one subdirectory.
    public static bool HasPlaywrightDll(string targetPathDirectory) => File.Exists(Path.Combine(targetPathDirectory, "Microsoft.Playwright.dll"));

    // $PLAYWRIGHT_BROWSERS_PATH, else ~/.cache/ms-playwright.
    public static string ResolvePlaywrightBrowsersRoot()
    {
        string? browsersRoot = Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH");
        if (string.IsNullOrWhiteSpace(browsersRoot))
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(userProfile, ".cache", "ms-playwright");
        }

        return browsersRoot;
    }

    // The browsers root must contain at least one subdirectory (one browser build).
    public static bool PlaywrightBrowsersInstalled(string browsersRoot)
    {
        if (!Directory.Exists(browsersRoot))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateDirectories(browsersRoot).Any();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The Playwright preflight of `check` (moved from CheckCommand, #1369
    // S4-1b): the not-installed message when a large project of the run
    // references Playwright and no browser is installed, else null.
    public static string? PlaywrightProblem(IReadOnlyList<TestProject> testProjects)
    {
        ArgumentNullException.ThrowIfNull(testProjects);
        string browsersRoot = ResolvePlaywrightBrowsersRoot();
        foreach (TestProject project in testProjects)
        {
            if (project.Tier.Tier is not "large")
            {
                continue;
            }

            string targetDirectory = Path.GetDirectoryName(project.TargetPath) ?? string.Empty;
            if (HasPlaywrightDll(targetDirectory) && !PlaywrightBrowsersInstalled(browsersRoot))
            {
                return PlaywrightNotInstalledMessage;
            }
        }

        return null;
    }
}
