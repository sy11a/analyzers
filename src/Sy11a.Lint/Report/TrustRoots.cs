using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// The trust roots for the check run. Decided by sy11a-lint itself from the host environment,
// not from values a project recorded in its build (a recorded value alone is consumer
// controlled: every property a project records can be set from Directory.Build.targets or a
// CI workflow). The recorded NuGetPackageRoot, NetCoreRoot and Sy11aSdkDirVersion are still
// carried in the manifest so the lint can detect a mismatch (then it's SY-BUILDPROP), but the
// trust decisions in IsTrustedSource / IsTrustedPackageDir always use the values computed
// here.
//
// Per M4 fix 7 finding 1: the repository cannot configure either root. The packages root
// comes from NUGET_PACKAGES or from `dotnet nuget locals global-packages --list` run in a
// fresh empty temp directory outside the repository, with NUGET_PACKAGES unset in the child
// (so only machine / user-level NuGet config applies). The .NET root comes from the install
// running sy11a-lint itself: RuntimeEnvironment.GetRuntimeDirectory() is
// `<root>/shared/Microsoft.NETCore.App/<v>/` and the root is its parent. SdkVersion is a
// cross-check only: `dotnet --version` in the build's working directory is the value
// `global.json` selected, and the lint compares it against the build's recorded
// Sy11aSdkDirVersion. It is not a trust root (no path is trusted because of it).
//
// #1064: the probe answers to the config the gate wrote and to the user's own config
// above it, and to nothing else. The gate writes its own nuget.config in the working
// root, and the probe takes no config file of its own - so a config file standing above
// the root would answer it, and a crafted one could move the global packages folder
// under the gate's trust. The probe therefore runs in the gate's own private root
// (GateNuGetConfig.CreatePrivateRoot): a fresh directory under the user's cache root,
// writable by the gate's user alone, whose whole chain up to the file-system root is
// owned by the gate's user or by root and is writable by no other account (a group may
// write only when it is the user's own private group). The ownership is read through
// the libc stat (the gate's one stat read), and a host where that read cannot run at
// all - not Linux, an architecture whose struct layout is unknown, a libc that exports
// no plain stat - refuses the run instead of skipping the ownership check.
// The temp directory is not such a place - it is world-writable, so a config
// file planted there (any user, any process) would answer every run on the
// host. The probe therefore takes NO run-tree fallback: the run's own tree
// stands in that temp directory, and a config file planted there after the one
// ancestor check would answer the probe and move the packages root. Only the
// two verifications, which name their own config (--configfile), may stand
// there. A config file of another account above the root refuses the run; the
// user's own config is read as it always was, and a config file of the user
// that NuGet cannot read is a gate error that names the file.
internal sealed class TrustRoots
{
    public TrustRoots(string packagesRoot, string netCoreRoot, string? sdkVersion)
        : this(packagesRoot, netCoreRoot, sdkVersion, repositoryRoot: string.Empty, !string.IsNullOrEmpty(packagesRoot) && !string.IsNullOrEmpty(netCoreRoot))
    {
    }

    public TrustRoots(string packagesRoot, string netCoreRoot, string? sdkVersion, string repositoryRoot)
        : this(packagesRoot, netCoreRoot, sdkVersion, repositoryRoot,
               !string.IsNullOrEmpty(packagesRoot) && !string.IsNullOrEmpty(netCoreRoot))
    {
    }

    private TrustRoots(string packagesRoot, string netCoreRoot, string? sdkVersion, string repositoryRoot, bool valid)
    {
        PackagesRoot = packagesRoot;
        NetCoreRoot = netCoreRoot;
        SdkVersion = sdkVersion;
        RepositoryRoot = repositoryRoot;
        Valid = valid;
        EffectivePackagesRoot = packagesRoot;
    }

    public string PackagesRoot { get; }

    // The run's EFFECTIVE packages root (#962 review, M-3): the root the
    // run's own consumers read. PackagesRoot above stays the HOST's answer
    // (what NUGET_PACKAGES or `dotnet nuget locals` spelled); this member
    // is the same path unless the restore sandbox's .nuget throwaway
    // covered the host's root - the default ~/.nuget/packages layout on a
    // cold or partial host. The restore then wrote the run's packages
    // into the throwaway under the run directory and the real root is
    // empty of them by construction, so the post-restore closure check,
    // the build sandbox (which mounts the throwaway at $HOME/.nuget
    // read-only) and the report-time reads of what the build loaded all
    // follow this spelling. BuildSandboxStage.PrepareAsync stamps it once
    // (WithEffectivePackagesRoot) after RestoreHomeBinds.Prepare; until
    // then - and on every run whose packages root no throwaway covers,
    // and on the platforms without sandbox support - it stays equal to
    // PackagesRoot, exactly the behaviour before #962. The recorded paths
    // the build hands back are spelled at the $HOME path the sandbox
    // mounted (the host root's own spelling), so PLACEMENT stays on
    // PackagesRoot; only the host-side READS follow this member.
    public string EffectivePackagesRoot { get; internal set; }

    // The one M-3 stamp: a copy of the trust roots with the run's
    // effective packages root set to the .nuget throwaway's spelling of
    // it (RestoreHome.EffectivePackagesRoot, computed by
    // RestoreHomeBinds.Prepare). Everything else - the host's answer
    // included - is carried over unchanged.
    internal TrustRoots WithEffectivePackagesRoot(string effectivePackagesRoot)
    {
        return new TrustRoots(PackagesRoot, NetCoreRoot, SdkVersion, RepositoryRoot, Valid)
        {
            EffectivePackagesRoot = effectivePackagesRoot,
            RunTempRoot = RunTempRoot,
            RunTempDirectorySpelling = RunTempDirectorySpelling,
        };
    }

    // One path's spelling at the run's effective packages root (M-3): a
    // path under the host's PackagesRoot keeps its relative tail under
    // EffectivePackagesRoot, so a host-side read of what the build loaded
    // opens the bytes the restore actually wrote (in the throwaway); any
    // other path - and the warm case's equal roots - is returned
    // unchanged.
    internal string ToEffectivePackagesRootSpelling(string path)
    {
        if (string.IsNullOrEmpty(path) || string.Equals(EffectivePackagesRoot, PackagesRoot, StringComparison.Ordinal))
        {
            return path;
        }

        string root = PackagesRoot.TrimEnd(Path.DirectorySeparatorChar);
        return path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison)
            ? Path.Combine(EffectivePackagesRoot, path[(root.Length + 1)..])
            : path;
    }

    public string NetCoreRoot { get; }

    public string? SdkVersion { get; }

    // The run's own tree (the run's temp root): where the gate's private roots
    // stand when the home cannot give one - the cold home under the
    // world-writable temp directory (GateNuGetConfig.CreatePrivateRoot). Only a
    // command that names its own config (--configfile) may stand there: the two
    // verifications name theirs, the `dotnet nuget locals` probe does not and
    // takes no fallback. Null when the caller has no run tree of its own (a
    // caller that only resolves the roots), and a home that cannot give a
    // private root refuses the run then, as it did before.
    public string? RunTempRoot { get; init; }

    // The host TMPDIR as the run spelled it (Path.GetTempPath(), read once by
    // the command that created the run's temp root under its resolved form,
    // #1379): the restore's placement refusal (RunTempRootPlacement
    // .RestoreRefusal) compares this spelling, never a second read of the
    // environment. Null when the caller set none; the refusal then reads
    // Path.GetTempPath() itself.
    public string? RunTempDirectorySpelling { get; internal set; }

    // The repository the run is for. Used by the trust checks (PackageLocation) to refuse
    // any resolved path that lands under the repository, and by SY-SDK cross-checks. A
    // trust failure path may set this to the empty string (see the check command's
    // WriteTrustFailureReport).
    public string RepositoryRoot { get; }

    // True only when both roots were determined. False means the check caller caught a
    // TrustFailureException and substituted empty roots; every trust-using check must
    // treat that as "root is unknown" and fail closed.
    public bool Valid { get; }

    public static StringComparison PathComparison { get; } =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // The one ResolveAsync: the run's own tree (the run's temp root) rides on
    // the roots: the gate's private roots stand under it when the home cannot
    // give one, and the verify and the inject read it from here. A caller that
    // has no run tree of its own passes `runTempRoot: null`.
    public static async Task<TrustRoots> ResolveAsync(string buildWorkingDirectory, string repositoryRoot, string? runTempRoot, CancellationToken cancellationToken)
    {
        // Per M4 review 3 finding 5: the .NET root is the first thing resolved, so the
        // trustworthy `dotnet` (the one running sy11a-lint itself) is known before any
        // child `dotnet` is invoked. The first child invocation in
        // ResolvePackagesRoot / TryResolveCrossCheckSdkVersion would otherwise look up
        // `dotnet` on PATH, where a fake dotnet could be planted and forge the trust
        // answer (e.g. report any packages folder and any version).
        string netCoreRoot = ResolveNetCoreRoot(repositoryRoot);
        string dotnetPath = ResolveTrustedDotnetPath(netCoreRoot);

        string packagesRoot = await ResolvePackagesRootAsync(repositoryRoot, dotnetPath, cancellationToken).ConfigureAwait(false);
        string? sdkVersion = await TryResolveCrossCheckSdkVersionAsync(buildWorkingDirectory, dotnetPath, cancellationToken).ConfigureAwait(false);

        return new TrustRoots(packagesRoot, netCoreRoot, sdkVersion, repositoryRoot) { RunTempRoot = runTempRoot };
    }

    // Per M4 review 3 finding 5: `dotnet` is invoked as
    // `Path.Combine(netCoreRoot, "dotnet")` so a fake `dotnet` on PATH cannot forge
    // trust answers. A missing file (the install was relocated, partial, or doesn't
    // exist at the trusted root) is `SY-TRUST`, not a silent fallback to PATH.
    public static string ResolveTrustedDotnetPath(string netCoreRoot)
    {
        if (PathHelper.TryFindUntrustedSpelling(netCoreRoot, out UntrustedSpelling reason))
        {
            throw new TrustFailureException(
                $"the .NET root {netCoreRoot} {PathHelper.DescribeUntrustedSpelling(reason)}; the install is not usable");
        }

        string dotnetPath = OperatingSystem.IsWindows()
            ? Path.Combine(netCoreRoot, "dotnet.exe")
            : Path.Combine(netCoreRoot, "dotnet");

        if (!File.Exists(dotnetPath))
        {
            throw new TrustFailureException(
                $"the trusted dotnet is missing at {dotnetPath}; the .NET install at {netCoreRoot} is not usable");
        }

        return dotnetPath;
    }

    private static async Task<string> ResolvePackagesRootAsync(string repositoryRoot, string dotnetPath, CancellationToken cancellationToken)
    {
        // Per M4 fix 7 finding 1: the packages root is not allowed to come from the
        // repository's nuget.config (which can set `globalPackagesFolder`). Honour
        // NUGET_PACKAGES if set in the host; otherwise ask `dotnet nuget locals` in a
        // fresh empty dir outside the repository, with NUGET_PACKAGES unset in the
        // child, so only machine / user-level NuGet config applies.
        string? envValue = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (!string.IsNullOrEmpty(envValue))
        {
            return ValidateRoot(envValue, "NUGET_PACKAGES", repositoryRoot);
        }

        // #1064: the probe's own root is the gate's private root, never a directory in
        // the world-writable temp directory: `dotnet nuget locals` takes no config file
        // of its own, so NuGet walks the ancestors of the probe's working directory
        // itself, and a config file standing there would answer the probe. The refusal
        // of the private root names the directory at fault and the fix (the chmod that
        // takes the write bit away, or the cache root the user can point the gate at).
        //
        // M1: the probe takes NO run-tree fallback. The run's own tree stands in the
        // world-writable temp directory, and the ancestor check is one look in time: a
        // config file planted in the temp directory after that look answers the probe,
        // and a globalPackagesFolder in it moves the packages root the trust checks are
        // anchored on. Only the two verifications - which name their own config with
        // --configfile - may stand in the run's tree.
        (string? probeRoot, string? refusal) = GateNuGetConfig.CreatePrivateRoot("nuget-locals", repositoryRoot, runTempRootOfACommandThatNamesItsOwnConfig: null);
        if (probeRoot is null)
        {
            throw new TrustFailureException(
                $"the gate could not own a private directory for the dotnet nuget locals probe: {refusal}; the probe must not run where another account can write a nuget.config above it");
        }

        try
        {
            PrepareProbeWorkingRoot(probeRoot);

            string[] lines = await RunDotnetAsync(probeRoot, "NUGET_PACKAGES", dotnetPath, cancellationToken, "nuget", "locals", "global-packages", "--list").ConfigureAwait(false);
            if (GlobalPackagesPath(lines) is { } reported)
            {
                return ValidateRoot(reported, "dotnet nuget locals global-packages", repositoryRoot);
            }
        }
        finally
        {
            try { Directory.Delete(probeRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        throw new TrustFailureException("dotnet nuget locals global-packages --list did not report a global-packages path");
    }

    // The global-packages path the probe reported, or null when its output
    // carries none: the line that names the key and the path that follows the
    // colon. The probe prints one line per cache it knows, and the global
    // packages one is the answer.
    private static string? GlobalPackagesPath(string[] lines)
    {
        foreach (string raw in lines)
        {
            int colonAt = raw.IndexOf(':', StringComparison.Ordinal);
            if (colonAt < 0)
            {
                continue;
            }

            string key = raw[..colonAt].Trim();
            if (!key.EndsWith("global-packages", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string value = raw[(colonAt + 1)..].Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }

    // The probe's working root, prepared for the probe (#1064): the gate writes its
    // own config in it and asks only while no config file stands above it. The probe
    // takes no config file of its own, so a config file above the root would still
    // answer it - and a crafted one could move the global packages folder under the
    // gate's trust. The root is the gate's private root: every account that could
    // write above it is the gate's own user or root.
    private static void PrepareProbeWorkingRoot(string probeRoot)
    {
        if (GateNuGetConfig.Write(probeRoot) is null)
        {
            throw new TrustFailureException(
                "the gate could not write its own nuget.config for the dotnet nuget locals probe");
        }

        RefuseAncestorConfig(probeRoot);
    }

    // The config file above the probe's working root: a config file of another
    // account refuses the run (#1064) - the probe must not be answered by a
    // file the gate did not write and the user does not own. The user's own
    // config (or root's) is read as it always was: NuGet reads it, and a
    // restore of a repository under the user's home reads it too. A config
    // file of the user that NuGet cannot read refuses the run as well, and
    // the refusal names the file.
    private static void RefuseAncestorConfig(string probeRoot)
    {
        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(probeRoot);
        if (answer.Verdict is GateNuGetConfig.AncestorConfigVerdict.None
            or GateNuGetConfig.AncestorConfigVerdict.Allowed)
        {
            return;
        }

        throw new TrustFailureException(
            answer.Message ?? "a config file above the dotnet nuget locals probe's working root would answer the probe");
    }

    private static string ResolveNetCoreRoot(string repositoryRoot)
    {
        // Per M4 fix 7 finding 1: the .NET root is the install running sy11a-lint
        // itself, not what the repository's global.json + rollForward would pick.
        // RuntimeEnvironment.GetRuntimeDirectory() is
        // `<root>/shared/Microsoft.NETCore.App/<v>/` (or `.../<v>/<rid>/`); the root
        // is the segment immediately above `shared`. Independent of any
        // configuration in the repository, the operator, or the CI workflow.
        string runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        if (PathHelper.TryFindUntrustedSpelling(runtimeDir, out UntrustedSpelling reason))
        {
            throw new TrustFailureException(
                $"the .NET runtime directory {runtimeDir} {PathHelper.DescribeUntrustedSpelling(reason)}; the install is not usable");
        }

        string netCoreRoot = ExtractNetCoreRoot(runtimeDir);
        return ValidateRoot(netCoreRoot, "the .NET install running sy11a-lint", repositoryRoot);
    }

    private static string ExtractNetCoreRoot(string runtimeDir)
    {
        // Expected: <root>/shared/Microsoft.NETCore.App/<v>/  (or .../<v>/<rid>/).
        // Walk back to the segment "shared" and take the parent. No `..` segment is
        // present in a real runtime path (the check above guarantees it). Per M4
        // review 3 finding 10: when no `shared` segment exists at all, the install
        // layout is unexpected (e.g. a relocated or partial install) and the lint
        // cannot tell whether the directory above the runtime is the true .NET
        // root. Throw TrustFailureException instead of guessing by dropping the
        // last three segments.
        string normalized = PathHelper.NormalizeAbsolute(runtimeDir).TrimEnd('/');
        string[] segments = normalized.Split('/');
        for (int i = segments.Length - 1; i >= 0; i--)
        {
            if (string.Equals(segments[i], "shared", PathComparison))
            {
                return string.Join('/', segments, 0, i);
            }
        }

        throw new TrustFailureException(
            $"the .NET runtime directory {normalized} has no 'shared' segment; the install layout is unexpected and cannot be trusted");
    }

    // The cross-check SDK version: the value `global.json` selected for the build. It
    // runs in the build's working directory because that is where the rollForward
    // decision is taken; the result is only used by CheckTrustSdkVersionMismatch
    // (RepositoryChecks), which compares it against the build's recorded
    // Sy11aSdkDirVersion. It is not a path trust root. Per M4 review 3 finding 10:
    // a failing `dotnet --version` is a SY-TRUST, not a skip - the build cannot be
    // verified against any SDK, so the run fails closed. Per M4 review 4 finding
    // 13: an empty `--version` output is also a SY-TRUST - a dotnet that prints
    // nothing is not a dotnet we can cross-check against.
    private static async Task<string?> TryResolveCrossCheckSdkVersionAsync(string buildWorkingDirectory, string dotnetPath, CancellationToken cancellationToken)
    {
        string version = await RunDotnetSingleAsync(buildWorkingDirectory, dotnetPath, cancellationToken, "--version").ConfigureAwait(false);
        string trimmed = version.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new TrustFailureException("dotnet --version produced no output; the SDK cannot be cross-checked");
        }

        return trimmed;
    }

    private static string ValidateRoot(string value, string source, string repositoryRoot)
    {
        // Per M4 fix 7 finding 2: reject a path with `.` or `..` segments, or a
        // `\` on Unix (#841), before any normalisation, so a build-file line
        // cannot redirect trust by lexical collapsing. The check is on the raw
        // value; NormalizeAbsolute below would otherwise hide the attack.
        if (PathHelper.TryFindUntrustedSpelling(value, out UntrustedSpelling reason))
        {
            throw new TrustFailureException(
                $"{source} '{value}' {PathHelper.DescribeUntrustedSpelling(reason)}; the value is not a usable root");
        }

        string normalized = PathHelper.NormalizeAbsolute(value);
        if (normalized.Length is 0)
        {
            // Per M4 review 2 blocker 3: an env value of "/" or "NUGET_PACKAGES=" (empty)
            // trimmed to "" must not silently produce Valid=false with no SY-TRUST. Fail
            // closed with the source so the operator knows which env var is wrong.
            throw new TrustFailureException($"{source} resolved to an empty path; the install or working directory is not usable");
        }

        if (string.IsNullOrEmpty(repositoryRoot))
        {
            return TrimTrailingSlash(normalized);
        }

        string rootedRepo = PathHelper.NormalizeAbsolute(repositoryRoot);
        if (!rootedRepo.EndsWith('/', StringComparison.Ordinal))
        {
            rootedRepo += "/";
        }

        // Per M4 review 2 blocker 3: a root "inside the repository" was refused, but the
        // reverse case (a repository check-out that nests the root, e.g. CI checks out to
        // `<packagesRoot>/meziantou.analyzer/` and the .NET install underneath) was missed.
        // Both directions are checked here, OS comparison, on the normalised paths.
        if (normalized.StartsWith(rootedRepo, PathComparison)
            || rootedRepo.StartsWith(normalized + "/", PathComparison)
            || string.Equals(rootedRepo, normalized, PathComparison))
        {
            throw new TrustFailureException($"{source} resolved to {normalized}, which is at or inside the repository at {repositoryRoot}; move the install or pick a different working directory");
        }

        return TrimTrailingSlash(normalized);
    }

    // Roots are stored without a trailing slash: all path checks elsewhere compare against
    // `root + "/"` and a trailing slash on root would produce a false negative (e.g. "/foo"
    // + "/" = "/foo//"). Equal comparison still works because MismatchedTrustRoots trims on
    // both sides via PathsEqual.
    private static string TrimTrailingSlash(string normalized)
    {
        return normalized.Length > 0 && normalized[^1] == '/'
            ? normalized[..^1]
            : normalized;
    }

    // 2 minutes: a fresh `dotnet nuget locals` takes well under a second, and
    // `dotnet --version` is near-instant. Anything longer means the process is hanging
    // on something it should not be (network, deadlocked child, etc.) - kill it.
    public static readonly TimeSpan RunDotnetTimeout = TimeSpan.FromMinutes(2);

    // #1317: the SDK 11 `dotnet` no longer fails without a home - it creates
    // one (.dotnet, .cache, telemetry files) and exits 0, where SDK 10 exited
    // 1 and that exit code failed the trust query closed. The trust layer now
    // refuses the child itself: before any dotnet it starts, the HOME the
    // child will see - the value the allowlist put into its environment
    // (GateEnvironment.ApplyAllowlist copies the host's HOME / USERPROFILE
    // verbatim), not this process's own - must be set and must be an existing
    // directory. No path gains trust from the check; the child is just never
    // handed a home it would create.
    internal static void RefuseUnusableChildHome(ProcessStartInfo startInfo)
    {
        // The profile variable the platform's dotnet resolves its home from:
        // $HOME on Linux/macOS, %USERPROFILE% on Windows - the same pair the
        // allowlist forwards.
        string name = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";
        if (!startInfo.Environment.TryGetValue(name, out string? value) || string.IsNullOrEmpty(value))
        {
            throw new TrustFailureException($"{name} is not set for the child dotnet; the trust layer refuses to start a dotnet that would create it");
        }

        // A relative spelling resolves against a different working directory
        // for this process than for the child, so whether it exists cannot be
        // verified for the child - refuse it instead of guessing.
        if (!Path.IsPathFullyQualified(value))
        {
            throw new TrustFailureException($"{name} '{value}' is not an absolute path; the trust layer cannot verify it exists for the child dotnet");
        }

        // The last guard is inverted, so the throw ends the method (RCS1208).
        if (Directory.Exists(value))
        {
            return;
        }

        throw new TrustFailureException($"{name} '{value}' does not exist; the trust layer refuses to start a child dotnet that would create it");
    }

    public static async Task<string[]> RunDotnetAsync(string workingDirectory, string? unsetEnv, string dotnetPath, CancellationToken cancellationToken, params string[] args)
    {
        // One ArgumentList entry per argument: no quoting or joining, so a value can
        // never inject switches (the values here are trusted constants, but the runner
        // is shared and the shape is the guard).
        ProcessStartInfo startInfo = new(dotnetPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (string argument in args)
        {
            startInfo.ArgumentList.Add(argument);
        }
        // Per M4 review 4 finding 6: the trust query must see the allowlisted
        // environment (HOME, NUGET_PACKAGES, the proxy variables, ...), exactly like
        // every other child invocation. Clearing the environment means dotnet nuget
        // locals runs without $HOME, so the host's NuGet user config and default
        // packages folder are computed with missing data - which in CI can give a
        // different packages root than the build itself sees.
        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        if (!string.IsNullOrEmpty(unsetEnv))
        {
            // Setting a key in ProcessStartInfo.Environment to null removes the
            // variable for the child process. Per M4 fix 7 finding 1: dotnet nuget
            // locals must not see NUGET_PACKAGES from the host environment when we
            // want a fresh user/machine-level value.
            startInfo.Environment[unsetEnv] = null;
        }

        // #1317: the home this child will see is decided here - the allowlist
        // above is what hands it over - so the refusal reads the child's own
        // environment, before the child starts.
        RefuseUnusableChildHome(startInfo);

        Process? started;
        try
        {
            started = await ProcessStartRetry.StartAsync(startInfo, ProcessStartRetry.SystemStart, TimeProvider.System, cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            // No `dotnet` at the trusted path, missing executable bit, bad working
            // directory - any failure to launch becomes a trust failure (the install
            // can't be resolved, which is what the trust layer is meant to fail
            // closed on).
            throw new TrustFailureException(
                $"could not start dotnet {string.Join(' ', args)} in {workingDirectory}: {ex.Message}", ex);
        }

        if (started is null)
        {
            throw new TrustFailureException($"could not start dotnet {string.Join(' ', args)}");
        }

        using Process process = started;
        return await ReadToEndAsync(process, workingDirectory, args, cancellationToken).ConfigureAwait(false);
    }

    // Async reads of stdout and stderr concurrently (CA2025 / VSTHRD200), with a hard
    // timeout and a forced kill of the process tree on timeout. The two pipe reads
    // are awaited in parallel; the child closes its end of each pipe on exit, so
    // ReadToEndAsync completes promptly after WaitForExitAsync returns. Per M4 review
    // 4 finding 13: a pipe read cancelled after the process exited (rare; happens
    // when the child is killed mid-write) is wrapped as TrustFailureException so
    // the run still produces a SY-TRUST SARIF finding instead of bubbling
    // OperationCanceledException to Program.cs and exiting 2 with no SARIF.
    private static async Task<string[]> ReadToEndAsync(Process process, string workingDirectory, string[] args, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = new(RunDotnetTimeout);
        // Linked: a caller cancellation fires the same wait cancellation as a
        // timeout. The two are distinguished inside WaitWithTimeoutAsync so
        // the timeout keeps its TrustFailureException message and a caller
        // cancellation is re-raised unchanged for the run's OCE handler.
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        CancellationToken token = linked.Token;

        // Per M4 review 5 finding 7: ReadToEndAsync(token) returns a Task; an OCE
        // cannot be raised synchronously inside the try. The catch blocks were
        // dead - delete them. The pipe-read cancellation handler stays at the
        // await below; the launch-time pipe-open failure stays at the call site
        // (the catch around Start). The OCE's eventual surface (timeout or
        // RunDotnetAsync's own token) is wrapped once in WaitWithTimeoutAsync.
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(token);

        await WaitWithTimeoutAsync(process, workingDirectory, args, token, cancellationToken).ConfigureAwait(false);

        string stdout;
        string stderr;
        try
        {
            stdout = await stdoutTask.ConfigureAwait(false);
            stderr = await stderrTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            // The child exited but a pipe read still got cancelled (the token fired
            // before the read completed). Wrap so the run reports SY-TRUST instead
            // of letting the cancellation bubble to Program.cs.
            throw new TrustFailureException(
                $"dotnet {string.Join(' ', args)} in {workingDirectory} pipe read cancelled: {ex.Message}", ex);
        }

        if (process.ExitCode is not 0)
        {
            throw new TrustFailureException(
                $"dotnet {string.Join(' ', args)} in {workingDirectory} exited {process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)}: {stderr.Trim()}");
        }

        return stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task WaitWithTimeoutAsync(Process process, string workingDirectory, string[] args,
        CancellationToken token, CancellationToken callerToken)
    {
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }

            // The timeout fires the linked token via its own CTS; a caller
            // cancellation fires it via the caller's CTS. Re-raise caller
            // cancellation so the run's OCE handler in ProfileCheck runs;
            // keep the TrustFailureException for the timeout so the run still
            // produces a SY-TRUST SARIF finding.
            if (callerToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("the run was cancelled", ex, callerToken);
            }

            throw new TrustFailureException(
                $"dotnet {string.Join(' ', args)} in {workingDirectory} timed out after {RunDotnetTimeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}s", ex);
        }
    }

    public static async Task<string> RunDotnetSingleAsync(string workingDirectory, string dotnetPath, CancellationToken cancellationToken, params string[] args)
    {
        string[] lines = await RunDotnetAsync(workingDirectory, unsetEnv: null, dotnetPath, cancellationToken, args).ConfigureAwait(false);
        return lines.Length is 0 ? string.Empty : lines[0];
    }

    // Shared resolved-path helpers; they return paths, the trust verdict stays at
    // each call site (null means unresolvable or denied input; the verdict is
    // written out at every call site - never in a helper's return value).

    // The final-resolved path, or null when it has a `.`/`..` segment or does not resolve.
    internal static string? ResolvedPlain(string path)
    {
        if (PathHelper.HasUntrustedSpelling(path))
        {
            return null;
        }

        // #841: the resolved path is re-checked: a link target spelling '\' (Unix) is refused like a spelled input.
        if (PathHelper.ResolveFinal(path) is not { Length: > 0 } resolved
            || PathHelper.HasUntrustedSpelling(resolved))
        {
            return null;
        }

        return resolved;
    }

    // The final-resolved path, or null when it does not resolve or resolves under the repository.
    internal static string? ResolvedOutside(string path, string repositoryRoot)
    {
        if (PathHelper.ResolveFinal(path) is not { Length: > 0 } resolved
            || PathHelper.HasUntrustedSpelling(resolved) // #841: refuse a resolved link target that spells '\'
            || IsUnderRepository(resolved, repositoryRoot))
        {
            return null;
        }

        return resolved;
    }

    // True when `resolved` equals `root` or lies under it via its trailing-`/`
    // prefix. The callers pass PathHelper.ResolveFinal output, which is
    // '/'-spelled on every platform (NormalizeAbsolute folds '\\'), so the
    // separator is '/' and not Path.DirectorySeparatorChar. An empty root
    // contains nothing.
    internal static bool IsAtOrUnder(string resolved, string root)
    {
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        string rootWithSep = root.EndsWith('/', StringComparison.Ordinal) ? root : root + "/";
        return resolved.StartsWith(rootWithSep, PathComparison) || string.Equals(resolved, root, PathComparison);
    }

    // True when `resolved` lies under `root` and is not `root` itself: the strict
    // form of IsAtOrUnder for a check that refuses the root as a candidate (#1221,
    // InjectPackages.RefuseForeignPackageDir). The same '/'-spelled inputs and the
    // same trailing-`/` prefix; a candidate that is only the root spelled with a
    // trailing `/` is the root and is refused. An empty root contains nothing.
    internal static bool IsStrictlyUnder(string resolved, string root)
    {
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        string rootWithSep = root.EndsWith('/', StringComparison.Ordinal) ? root : root + "/";
        return resolved.Length > rootWithSep.Length && resolved.StartsWith(rootWithSep, PathComparison);
    }

    // The packages-root placement shared by the trust checks, in this order:
    // the candidate resolves outside the repository, the packages root resolves
    // outside the repository, and the resolved candidate is at or under the
    // resolved packages root. True only when all three hold, handing back both
    // resolved paths; otherwise the outs are null and the caller denies. It
    // places paths only - the trust verdict stays at each call site.
    internal static bool TryPlaceUnderPackagesRoot(string path, string packagesRoot, string repositoryRoot,
        [NotNullWhen(true)] out string? resolved, [NotNullWhen(true)] out string? resolvedPackagesRoot)
    {
        resolved = null;
        resolvedPackagesRoot = null;
        if (ResolvedOutside(path, repositoryRoot) is not { } resolvedPath
            || ResolvedOutside(packagesRoot, repositoryRoot) is not { } resolvedRoot
            || !IsAtOrUnder(resolvedPath, resolvedRoot))
        {
            return false;
        }

        resolved = resolvedPath;
        resolvedPackagesRoot = resolvedRoot;
        return true;
    }

    // True when `candidate` equals the resolved repository root or lies under it,
    // both sides through ResolveFinal (the same resolver, so a `\` in a name and
    // links on the root's path compare like with like); an empty root matches
    // nothing, and an unresolvable root denies - it covers the candidate (#815).
    internal static bool IsUnderRepository(string candidate, string repositoryRoot)
    {
        if (string.IsNullOrEmpty(repositoryRoot))
        {
            return false;
        }

        if (PathHelper.ResolveFinal(repositoryRoot) is not { Length: > 0 } resolvedRoot)
        {
            return true;
        }

        return IsAtOrUnder(candidate, resolvedRoot);
    }

    // The hash a recorded-hash map (VerifiedFiles / VerifiedDemotedConfigPaths)
    // holds for `resolved`: null when the key is missing or the recorded value is
    // null/empty, else the hash. Pure lookup: the trust verdict stays at the caller.
    internal static string? RecordedHash(IReadOnlyDictionary<string, string> map, string resolved)
        => map.TryGetValue(resolved, out string? recorded) && !string.IsNullOrEmpty(recorded) ? recorded : null;

    // Display-only (no trust decision): `resolved` without the `packagesRoot` segment
    // when it starts with the root's `dir/` prefix, otherwise `resolved` unchanged.
    internal static string RelativeToRoot(string resolved, string packagesRoot)
    {
        string trimmed = packagesRoot.EndsWith('/', StringComparison.Ordinal) ? packagesRoot[..^1] : packagesRoot;
        string prefix = trimmed + "/";
        if (resolved.StartsWith(prefix, PathComparison))
        {
            return resolved[trimmed.Length..];
        }

        return resolved;
    }
}
