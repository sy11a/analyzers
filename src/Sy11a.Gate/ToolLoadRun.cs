namespace Sy11a.Gate;

// The start of a tool's load child in ToolLoadSandbox (#1369 S4-2a, moved
// here from sy11a-arch's LoadChildProcess so sy11a-arch and sy11a-test do not
// each hold a copy). On Linux the child runs under ToolLoadSandbox's plan
// with the run's one bwrap: the real $HOME, the trusted dotnet, the run's
// packages folder, the host's packages root and the tool directory
// read-only, the repository and the run directory writable, no network, the
// PID namespace and --die-with-parent. Linux with no bwrap or with no
// packages of the run is refused (a BuildSandboxException, never a child on
// the host). Off Linux (decision 0009) the child runs unsandboxed and the
// tool says so on stderr.
//
// The child's environment carries the restore's NuGet pair
// (PackagesEnvironment): NUGET_PACKAGES the run's packages folder the
// restores wrote, NUGET_FALLBACK_PACKAGES the host's packages root, so the
// child resolves what the restore resolved (an MSBuild SDK the restore
// fetched into the run folder included). The caller owns the run directory.
public static class ToolLoadRun
{
    private const string PackagesVariable = "NUGET_PACKAGES";

    private const string FallbackVariable = "NUGET_FALLBACK_PACKAGES";

    // The child's sandbox, the directory it is started from, and its
    // working directory: on Linux ToolLoadSandbox's plan in the request's
    // subject, whose tool directory is the real path bound read-only, and
    // the repository the plan binds as the working directory (#1473: the
    // caller's cwd is no bind of the plan, ToolSandboxPlan.WorkingDirectory);
    // elsewhere no sandbox (decision 0009), the request's line on stderr,
    // and the request's unsandboxed working directory. Linux (the supported
    // platform, BuildSandboxProbe.IsSupportedPlatform) with no bwrap is never
    // run unsandboxed (#1369 review minor 5): the sandbox decision gives Linux
    // a bwrap or refuses the run before this point, so a null bwrap here is a
    // broken invariant, refused with the request's NoBubblewrapRefusal. Every
    // refusal is a BuildSandboxException.
    public static async Task<ToolLoadStart> PlanAsync(ToolLoadRequest request, string runDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.BubblewrapPath is { } bubblewrapPath)
        {
            ToolPackages packages = request.Packages ?? throw new BuildSandboxException(request.NoPackagesRefusal);
            ToolLoadPlan plan = ToolLoadSandbox.Prepare(bubblewrapPath, request.RepositoryRoot, runDirectory, request.DotnetPath, packages, request.ToolDirectory, request.Workspace, request.SandboxSubject, request.OverlayTool);
            return new ToolLoadStart(plan.Sandbox, plan.ToolDirectory, ToolSandboxPlan.WorkingDirectory(request.RepositoryRoot));
        }

        if (BuildSandboxProbe.IsSupportedPlatform)
        {
            throw new BuildSandboxException(request.NoBubblewrapRefusal);
        }

        await Console.Error.WriteLineAsync(request.UnsandboxedPlatformLine, cancellationToken).ConfigureAwait(false);
        return new ToolLoadStart(Sandbox: null, request.ToolDirectory, request.UnsandboxedWorkingDirectory);
    }

    // The restore's and the load's NuGet pair, the run's packages folder
    // first: none off the sandboxed platform (no packages of the run; the
    // child uses the host's own folder).
    public static IReadOnlyList<KeyValuePair<string, string>> PackagesEnvironment(ToolPackages? packages)
    {
        if (packages is null)
        {
            return [];
        }

        return
        [
            new(PackagesVariable, packages.RunFolder),
            new(FallbackVariable, packages.HostRoot),
        ];
    }

    // One load child: PlanAsync, then the trusted dotnet through
    // BuildProcess in the start's working directory under its sandbox, with
    // the NuGet pair and `extraEnvironment`. A plan that cannot be built and a
    // bwrap that did not start (its own `bwrap: ` first line) are the result's
    // SandboxRefusal, never retried. So is an `extraEnvironment` entry that
    // names one of the NuGet pair (#1369 S4-2a review minor): the run sets
    // the pair itself, and an override would point the child at another
    // packages folder; nothing is planned or started then. `argumentsFor`
    // gets the tool directory the start binds (ToolLoadStart.ToolDirectory,
    // the real path the plan binds read-only, or the request's own off the
    // sandboxed platform), once the plan is known, so no argument names a
    // spelling the sandbox does not bind (#1369 S4-2b review minor 2:
    // sy11a-test's build logger).
    public static async Task<ToolLoadResult> RunAsync(ToolLoadRequest request, Func<string, IReadOnlyList<string>> argumentsFor, string runDirectory, IReadOnlyList<KeyValuePair<string, string>> extraEnvironment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(argumentsFor);
        ArgumentNullException.ThrowIfNull(extraEnvironment);
        if (PackagesOverride(extraEnvironment) is { } overridden)
        {
            return new ToolLoadResult(Process: null, $"the load's extra environment sets {overridden}, which the load sets itself to the run's packages (decision 0009, #1369)");
        }

        try
        {
            ToolLoadStart start = await PlanAsync(request, runDirectory, cancellationToken).ConfigureAwait(false);
            KeyValuePair<string, string>[] environment = [.. PackagesEnvironment(request.Packages), .. extraEnvironment];
            BuildProcessResult result = await BuildProcess.RunAsync(request.DotnetPath, argumentsFor(start.ToolDirectory), start.WorkingDirectory, environment, start.Sandbox, cancellationToken).ConfigureAwait(false);
            BuildProcess.ThrowIfSandboxDidNotStart(start.Sandbox, result);
            return new ToolLoadResult(result, SandboxRefusal: null);
        }
        catch (BuildSandboxException ex)
        {
            return new ToolLoadResult(Process: null, ex.Message);
        }
    }

    // The first entry of `environment` that names one of the NuGet pair
    // (ordinal), or null.
    private static string? PackagesOverride(IReadOnlyList<KeyValuePair<string, string>> environment)
    {
        foreach (KeyValuePair<string, string> entry in environment)
        {
            if (string.Equals(entry.Key, PackagesVariable, StringComparison.Ordinal)
                || string.Equals(entry.Key, FallbackVariable, StringComparison.Ordinal))
            {
                return entry.Key;
            }
        }

        return null;
    }
}
