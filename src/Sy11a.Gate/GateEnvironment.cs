using System.Diagnostics;

namespace Sy11a.Gate;

// Per M4 review 3 finding 5: every child `dotnet` invocation (build, project graph,
// TrustRoots self-call) sees the same allowlisted environment. The host environment is
// erased so MSBUILD* / DOTNET_* / GIT_* cannot be planted by a consumer's CI hooks or
// by a tracked build file that targets the build process. PATH is rebuilt from the
// trusted .NET root plus the system folders so the build can locate the dotnet
// binary and standard tools. Anything else reaches the child only if a caller opts
// in (StartInfo.Environment[...] = ...) after ApplyAllowlist.
public static class GateEnvironment
{
    // The allowlisted variable names exactly as they appear on Linux and Windows.
    // Both casings are allowed for any name that has a documented case-insensitive
    // form; the match is on the variable name as the host set it. Per M4 review 4
    // finding 14: the Windows-only entries (SystemRoot, USERPROFILE, APPDATA,
    // LOCALAPPDATA, ProgramData, ProgramFiles) are forwarded so NuGet and standard
    // SDK helpers can locate the user profile and the program data folder on
    // Windows CI; the host snapshot filter (case-insensitive) is what actually
    // forwards them only on a Windows host.
    private static readonly string[] _exactNames =
    [
        "HOME",
        "TMPDIR",
        "USER",
        "LANG",
        "LC_ALL",
        "LC_COLLATE",
        "LC_CTYPE",
        "LC_MESSAGES",
        "LC_MONETARY",
        "LC_NUMERIC",
        "LC_TIME",
        "NUGET_PACKAGES",
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "NO_PROXY",
        "http_proxy",
        "https_proxy",
        "no_proxy",
        // Only nuget.exe on .NET Framework reads this one (the legacy V1
        // credential providers); the dotnet CLI does not, and the
        // `NUGET_CREDENTIALPROVIDER` prefix below matches it anyway, so the
        // exact entry documents the intent and changes nothing.
        "NUGET_CREDENTIALPROVIDERS_PATH",
        "NUGET_CREDENTIALPROVIDER_CREDENTIALS",
        "NUGET_CREDENTIALPROVIDER_TIMEOUT_SECONDS",
        "NUGET_CREDENTIALPROVIDER_VALIDATE_HTTP_CERTIFICATE",
        "NUGET_CREDENTIALPROVIDER_FORCE_INTERACTIVE",
        "VSS_NUGET_EXTERNAL_FEED_ENDPOINTS",
        "VSS_NUGET_FEED_CREDENTIAL_TYPE",
        "VSS_NUGET_USE_MAUI_AUTHENTICATION",
        "DOTNET_CLI_TELEMETRY_OPTOUT",
        "DOTNET_NOLOGO",
        "DOTNET_SKIP_FIRST_TIME_EXPERIENCE",
        "SystemRoot",
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "ProgramData",
        "ProgramFiles",
    ];

    // Names matched by prefix (case-insensitive): any variable whose key starts with
    // these is preserved verbatim. The list is exactly as the brief allows.
    private static readonly string[] _prefixes =
    [
        "LC_",
        "NUGET_CREDENTIALPROVIDER",
        "VSS_NUGET_",
    ];

    // The system folders (Linux + Windows) that PATH must always include. Anything
    // else on PATH from the host (a CI-installed /opt, a tooling dir a user added,
    // ...) is dropped so a fake `dotnet` on PATH cannot win.
    private static readonly string[] _systemPathSegmentsLinux =
    [
        "/usr/bin",
        "/bin",
    ];

    private static readonly string[] _systemPathSegmentsWindows =
    [
        @"C:\Windows\system32",
        @"C:\Windows",
        @"C:\Program Files\dotnet",
    ];

    // #1391: the temp directory the run resolved its own temp root under
    // (RunTempDirectory, #1379/#1388), for the host-side children of that
    // run. The host's TMPDIR is spelled as the user set it, and a link on
    // that spelling is the one the run refused to read its own tree
    // through; a child handed the spelling would read through it again.
    // Flow-local (AsyncLocal), so concurrent runs in one process (the
    // in-process test hosts) each hand their children their own directory,
    // and a run's scope ends with the run (UseRunTempDirectory).
    private static readonly AsyncLocal<RunTempDirectoryScope?> _runTempDirectory = new();

    // Hands the run's resolved temp directory to every child this flow
    // starts through ApplyAllowlist, as TMPDIR, until the scope is disposed
    // (the nearest enclosing scope still open comes back). A no-op on a platform without the
    // build sandbox (BuildSandboxProbe.IsSupportedPlatform false): the run
    // keeps the spelled TMPDIR there, as before #1379, and so do its
    // children.
    public static IDisposable UseRunTempDirectory(string resolvedTempDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(resolvedTempDirectory);
        RunTempDirectoryScope scope = new(resolvedTempDirectory, _runTempDirectory.Value);
        if (BuildSandboxProbe.IsSupportedPlatform)
        {
            _runTempDirectory.Value = scope;
        }

        return scope;
    }

    public static void ApplyAllowlist(ProcessStartInfo startInfo, string dotnetPath)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        // Copy the host values for every name in the allowlist. The names are matched
        // case-insensitively against the host environment, so `http_proxy` from a
        // shell is propagated as `HTTP_PROXY` (whatever the child expects). We
        // forward the value verbatim, normalising only the name to the host-set form.
        Dictionary<string, string>? caseInsensitiveHost = BuildCaseInsensitiveHostSnapshot();

        startInfo.Environment.Clear();

        if (caseInsensitiveHost is not null)
        {
            foreach (string allowed in _exactNames)
            {
                if (caseInsensitiveHost.TryGetValue(allowed, out string? value))
                {
                    startInfo.Environment[allowed] = value;
                }
            }

            foreach (string prefix in _prefixes)
            {
                foreach (KeyValuePair<string, string> hostEntry in caseInsensitiveHost)
                {
                    if (hostEntry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && !startInfo.Environment.ContainsKey(hostEntry.Key))
                    {
                        startInfo.Environment[hostEntry.Key] = hostEntry.Value;
                    }
                }
            }
        }

        // #1391: a run that resolved its temp directory hands the child
        // that directory, never the spelling it resolved.
        if (_runTempDirectory.Value?.Directory is { Length: > 0 } runTempDirectory)
        {
            startInfo.Environment["TMPDIR"] = runTempDirectory;
        }

        BuildAllowlistedPath(dotnetPath, startInfo);

        // The allowlist names no variable of the interpreter class today (the
        // loader's LD_*, the shell's BASH_ENV, the runtime's profiler and
        // startup-hook words, node's and OpenSSL's module words), so the
        // clear above already drops them. The strip makes that a rule of its
        // own instead of a property of the list: a name added to the list
        // later, or a prefix that grows to cover one, cannot carry a planted
        // word into the trusted dotnet, the signature verify or the bump
        // install (#1042). The same lists as every other child take.
        GitProcess.GitEnvironment.StripInterpreter(startInfo);
    }

    private static Dictionary<string, string>? BuildCaseInsensitiveHostSnapshot()
    {
        Dictionary<string, string>? snapshot = null;
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            string? rawKey = entry.Key as string;
            if (string.IsNullOrEmpty(rawKey))
            {
                continue;
            }

            snapshot ??= [with(StringComparer.OrdinalIgnoreCase)];
            string? rawValue = entry.Value as string;
            snapshot[rawKey] = rawValue ?? string.Empty;
        }

        return snapshot;
    }

    // PATH = the trusted .NET folder plus the system folders, in that order, so the
    // first match wins. On Windows, the trusted folder is `dotnet` (the parent of
    // dotnet.exe) and the system folders are %SystemRoot% plus standard program files;
    // on Linux, the trusted folder is the parent of the dotnet binary plus /usr/bin
    // and /bin.
    private static void BuildAllowlistedPath(string dotnetPath, ProcessStartInfo startInfo)
    {
        List<string> entries = [];
        string? dotnetRoot = Path.GetDirectoryName(dotnetPath);
        if (!string.IsNullOrEmpty(dotnetRoot))
        {
            entries.Add(dotnetRoot);
        }

        string[] systemPathSegments = OperatingSystem.IsWindows()
            ? _systemPathSegmentsWindows
            : _systemPathSegmentsLinux;
        entries.AddRange(systemPathSegments);

        startInfo.Environment["PATH"] = string.Join(Path.PathSeparator.ToString(System.Globalization.CultureInfo.InvariantCulture), entries);
    }

    // One UseRunTempDirectory scope: its directory and the scope it
    // replaced. Dispose restores that scope once, and only while this scope
    // is still the flow's current one: a second Dispose is a no-op, and an
    // out-of-order Dispose (an outer scope ended before an inner one) never
    // reinstates a scope that has already ended over a newer one.
    private sealed class RunTempDirectoryScope(string directory, RunTempDirectoryScope? previous) : IDisposable
    {
        private int _disposed;

        public string Directory { get; } = directory;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0 || !ReferenceEquals(_runTempDirectory.Value, this))
            {
                return;
            }

            RunTempDirectoryScope? restored = previous;
            while (restored is { IsDisposed: true })
            {
                restored = restored.Previous;
            }

            _runTempDirectory.Value = restored;
        }

        private RunTempDirectoryScope? Previous => previous;

        private bool IsDisposed => Volatile.Read(ref _disposed) is not 0;
    }
}
