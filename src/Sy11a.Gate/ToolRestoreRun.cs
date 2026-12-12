
namespace Sy11a.Gate;

// The tool restore of #1369 S3-1, shared by sy11a-arch and sy11a-test
// (moved here from the arch's RestoreRunner in #1369 S4-1a, so the two
// tools do not each hold a copy). The restore executes repository targets
// (InitialTargets, hooks on the restore targets, Exec, inline tasks), so on
// Linux it runs in the gate's build sandbox through BuildProcess: the
// trusted dotnet by its full path, the GateEnvironment allowlist, node reuse
// off, the PID namespace and --die-with-parent, and the plan of
// ToolRestoreSandbox (the real $HOME read-only, the repository and a per-run
// directory writable, the SDK read-only). A plan that cannot be built or a
// bwrap that failed at run time (its own `bwrap: ` first line) is a refusal
// (ToolRestoreResult.SandboxRefusal), never retried or answered by a restore
// on the host. On a platform the sandbox does not support (decision 0009)
// the restore runs unsandboxed with the same allowlisted environment, into
// the host's own packages folder, and says so on stderr.
//
// A sandboxed restore writes into the run's packages (#1369 S3,
// ToolPackages): NUGET_PACKAGES names the run's own folder,
// NUGET_FALLBACK_PACKAGES the host's packages root, read-only in the
// sandbox, so a warm package is used in place and a miss downloads into the
// run folder. The caller owns that folder: it creates it with the decision
// (DecideWithPackagesAsync) and deletes it after the run (DeleteRunFolder).
public static class ToolRestoreRun
{
    // The text every refusal of the restore sandbox starts with; the tool
    // prefixes the raw refusal with it and maps it to its own id.
    public const string RefusalPrefix = "the restore sandbox cannot run the restore: ";

    private const string HttpCacheVariable = "NUGET_HTTP_CACHE_PATH";

    // The restore's ArgumentList entries; `globalProperties` carries profile
    // mode's gate.json build.properties as `-p:Name=Value` switches, escaped
    // the way `BuildPropertyValue.Escape` does ('%' first,
    // then ';' and ','), so a value like "x;NoWarn=CA1822" or "x,y" stays one
    // property and never smuggles another switch onto the command line.
    public static IReadOnlyList<string> Arguments(string fullTarget, IReadOnlyDictionary<string, string>? globalProperties)
    {
        List<string> arguments = ["restore", fullTarget, "-nologo", "-noAutoResponse", "-nodeReuse:false"];
        if (globalProperties is { Count: > 0 })
        {
            foreach ((string name, string value) in globalProperties.OrderBy(static kvp => kvp.Key, StringComparer.Ordinal))
            {
                arguments.Add("-p:" + name + "=" + BuildPropertyValue.Escape(value));
            }
        }

        return arguments;
    }

    // #1369 S3: the run's sandbox decision (ToolSandboxDecision) and, on the
    // sandboxed platform, its packages (ToolPackages.ForRun: the host's
    // packages root, resolved by HostPackagesRoot concurrently with the
    // decision, and the run's own packages folder, named by
    // `runFolderPrefix` and created once the root passed). A refusal of
    // either is the decision's Refusal, and nothing is created then. Off the
    // sandboxed platform the packages are null: the restore uses the host's
    // own folder. The refusals name the calling tool's sandboxes
    // (`sandboxes`: ToolPackages.ArchSandboxes for the arch, #1519).
    public static async Task<(ToolSandboxDecision Decision, ToolPackages? Packages)> DecideWithPackagesAsync(string repositoryRoot, string runFolderPrefix, string sandboxes, CancellationToken cancellationToken)
    {
        // The host's effective packages root (HostPackagesRoot, outside any
        // repository), resolved beside the sandbox decision, or null when it
        // cannot be resolved - which ForRun then refuses. Off the sandboxed
        // platform nothing is started.
        Task<string?> hostRoot = BuildSandboxProbe.IsSupportedPlatform && HostPackagesRoot.ResolveDotnetOrNull() is { } dotnetPath
            ? HostPackagesRoot.ResolveAsync(dotnetPath, cancellationToken)
            : Task.FromResult<string?>(null);
        ToolSandboxDecision decision;
        try
        {
            decision = await ToolSandboxDecision.DecideAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // #1369 S3-1: the decision threw; the root probe it ran beside
            // is awaited before the throw goes on, never left running. Its
            // answer is not needed; a cancellation (the token the decision
            // saw) is the expected end and is swallowed, any other failure
            // of the probe surfaces.
            try
            {
                _ = await hostRoot.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The probe saw the same cancellation as the decision: nothing to report.
            }

            throw;
        }

        string? resolvedRoot = await hostRoot.ConfigureAwait(false);
        if (decision.Refusal is not null || decision.BubblewrapPath is null)
        {
            return (decision, null);
        }

        try
        {
            return (decision, ToolPackages.ForRun(resolvedRoot, runFolderPrefix, sandboxes));
        }
        catch (BuildSandboxException ex)
        {
            return (decision with { Refusal = ex.Message }, null);
        }
    }

    // One restore under the run's decision (which refused already when it
    // carried a refusal): no bwrap off the sandboxed platform is the
    // unsandboxed restore, no bwrap on it a refusal (never a restore on the
    // host, #1369 S4-1b), a bwrap without the network programs or without
    // the run's packages is a refusal, and a sandboxed restore runs in its
    // own per-run directory, removed after it.
    public static async Task<ToolRestoreResult> RunAsync(ToolRestoreRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.BubblewrapPath is not { } bubblewrapPath)
        {
            if (BuildSandboxProbe.IsSupportedPlatform)
            {
                return Refused("the sandbox decision carries no bubblewrap for the restore; on Linux the gate does not restore without its sandbox (decision 0009, #1369)");
            }

            await Console.Error.WriteLineAsync(request.UnsandboxedPlatformLine, cancellationToken).ConfigureAwait(false);
            BuildProcessResult unsandboxed = await BuildProcess.RunAsync(request.DotnetPath, request.Arguments, request.UnsandboxedWorkingDirectory, environment: null, sandbox: null, cancellationToken).ConfigureAwait(false);
            return new ToolRestoreResult(unsandboxed, SandboxRefusal: null);
        }

        // #1438 part b: the restore runs in a network namespace of its own
        // or not at all; a decision with a bwrap but no network programs
        // is refused, never answered by the host's network.
        if (request.Network is not { } network)
        {
            return Refused(RestoreNetwork.MissingProgramsMessage);
        }

        if (request.Packages is not { } packages)
        {
            return Refused("the sandboxed restore has no packages folder of its run");
        }

        // The run directory's one refusal is a temp folder that cannot
        // hold it (#1384); the plan's are caught in RunSandboxedAsync. Its
        // refusals name the tool's sandboxes as its packages do (#1519).
        DirectoryInfo runDirectory;
        try
        {
            runDirectory = ToolSandboxPlan.CreateRunDirectory(request.RunDirectoryPrefix, packages.Sandboxes);
        }
        catch (BuildSandboxException ex)
        {
            return Refused(ex.Message);
        }

        try
        {
            return await RunSandboxedAsync(request, bubblewrapPath, network, packages, runDirectory.FullName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ToolRunDirectories.Delete(runDirectory);
        }
    }

    // The run's packages folder, gone with the run (#1369 S3); none off the
    // sandboxed platform.
    public static void DeleteRunFolder(ToolPackages? packages)
    {
        if (packages is null)
        {
            return;
        }

        ToolRunDirectories.Delete(new DirectoryInfo(packages.RunFolder));
    }

    private static async Task<ToolRestoreResult> RunSandboxedAsync(ToolRestoreRequest request, string bubblewrapPath, RestoreNetworkPrograms network, ToolPackages packages, string runDirectory, CancellationToken cancellationToken)
    {
        try
        {
            BuildSandbox sandbox = ToolRestoreSandbox.Plan(bubblewrapPath, network, request.RepositoryRoot, runDirectory, request.DotnetPath, packages, request.ToolDirectory, request.Workspace);
            KeyValuePair<string, string>[] environment =
            [
                new(HttpCacheVariable, ToolRestoreSandbox.HttpCacheDirectory(runDirectory)),
                .. ToolLoadRun.PackagesEnvironment(packages),
            ];
            // #1473: the sandboxed restore starts in the repository the plan
            // binds, not in the caller's cwd (ToolSandboxPlan.WorkingDirectory).
            BuildProcessResult result = await BuildProcess.RunAsync(request.DotnetPath, request.Arguments, ToolSandboxPlan.WorkingDirectory(request.RepositoryRoot), environment, sandbox, cancellationToken).ConfigureAwait(false);
            BuildProcess.ThrowIfSandboxDidNotStart(sandbox, result);
            return new ToolRestoreResult(result, SandboxRefusal: null);
        }
        catch (BuildSandboxException ex)
        {
            return Refused(ex.Message);
        }
    }

    private static ToolRestoreResult Refused(string message) => new(Process: null, message);
}
