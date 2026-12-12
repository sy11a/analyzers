namespace Sy11a.Gate;

// #1369: the restore sandbox of a gate tool whose later steps read the
// restore's output outside this sandbox (sy11a-arch: since S2b the
// sandboxed load child, ToolLoadSandbox, opens the restored solution). The restore executes repository
// targets (InitialTargets, hooks on the restore targets, Exec, inline
// tasks), so it runs under the lint's bwrap profile (BuildSandboxArguments:
// PID and IPC namespaces, --die-with-parent, the closed /tmp and /run
// tmpfs, #1465) with the real $HOME read-only, started by BuildProcess with the
// GateEnvironment allowlist. The restore fetches from NuGet, so it cannot
// run under --unshare-net; since #1438 part b it runs in a network
// namespace of its own (BuildSandbox.OwnNetwork: setpriv, unshare and pasta in
// front of bwrap, the run directory's resolv.conf naming pasta's DNS
// forwarder), never in the host's, whose abstract unix sockets (the X
// server, #1437) and loopback listeners it would reach. The workspace load
// after it (ToolLoadSandbox) does not restore and gets no network at all.
//
// The plan is the lint's restore plan (a read-only real $HOME, per-run
// throwaways for what the restore must write there) cut to what the arch
// restore writes. The lint's restore also gets a throwaway of
// $HOME/.local/share/NuGet, a packages throwaway on a cold host and a
// configured writable packages root under $HOME
// (Sy11a.Lint.Check.RestoreHomeBinds), because its build reads the restored
// packages inside the next sandbox, where those throwaways are mounted. The
// arch's load child mounts no throwaway of the restore: packages restored
// into one would be invisible to it, and a writable real packages root
// would let repository code rewrite what a later run loads. So here the
// real ~/.nuget/packages and the rest of $HOME stay read-only, with two
// exceptions that die with the run (ToolRestoreHome): a throwaway of
// ~/.dotnet, always (the CLI's per-SDK first-run sentinels), and one of a
// cold ~/.nuget (the user NuGet.Config NuGet creates). The restore writes
// the repository (obj/, project.assets.json), the run directory and the
// run's own packages folder (ToolPackages.RunFolder, #1369 S3: a per-run
// folder NUGET_PACKAGES names for the restore and for the load child after
// it, deleted after the load). The host's packages root is NuGet's
// fallback folder (NUGET_FALLBACK_PACKAGES), read-only: a warm package is
// used in place, a miss downloads into the run folder. S3 retired the
// gate-owned packages folder every run and every repository shared, whose
// content nobody checked: NuGet skips a package whose `.nupkg.metadata`
// exists, so one repository's restore could plant a package whose
// build/*.targets and generators another repository's load child ran
// (residual (2) of #1369, closed). The
// restore's NuGet HTTP cache goes to the run directory (HttpCacheDirectory,
// named by NUGET_HTTP_CACHE_PATH), as the lint's build does it (N13 item 6),
// so the vulnerability-data refresh never needs a writable place under the
// read-only $HOME.
//
// Read-only: the real $HOME (the early bind, BuildSandboxArguments), the
// real directory of the trusted dotnet the restore runs (the SDK and its
// MSBuild, so the restore cannot rewrite the SDK the load child starts
// next); the repository's git state (ToolGitDirectories, #1441: the
// change set, the clone baseline and the coupling log are read from git
// after the sandboxes, so restore-time code must not rewrite a ref or an
// object; the repository and its git directories are pinned); the host's
// packages root, also under $HOME (ToolHostPackagesRoot, #1369 S3, #1425:
// NuGet's fallback folder, and the lint's verified analyzers a concurrent
// lint run builds against); and the profile workspace of a `--workspace` run, pinned too
// (ProfileWorkspaceBind, #1447: the manifest, gate.json and the verdicts a
// later run judges by); and, since #1369 S3-2, the tool's own directory
// and the gate's installed tool folders beside it (ToolSandboxPlan.ToolDirectory,
// GateToolDirectories). Writable: the repository root, the run directory and the
// run's packages folder, each refused when it is $HOME or contains it
// (SandboxHomeGuards, M-1). Every
// refusal is a BuildSandboxException the caller maps to SY-SANDBOX. The
// path refusals and the trusted dotnet's real directory are
// ToolSandboxPlan's, shared with the workspace load's plan (ToolLoadSandbox).
public static class ToolRestoreSandbox
{
    // The subject the refusals name, the lint restore plan's own words.
    public const string SandboxSubject = "the restore sandbox";

    // The run directory's NuGet HTTP cache, created empty by Plan.
    public static string HttpCacheDirectory(string runDirectory) => Path.Combine(runDirectory, "http-cache");

    // The plan for one restore: `bubblewrapPath` is the decision's resolved,
    // probed bwrap (BuildSandboxProbe.ResolveAvailableAsync), `network` the
    // same decision's setpriv, unshare and pasta (#1438 part b; the plan writes the
    // resolv.conf into the run directory, after every refusal), `dotnetPath`
    // the trusted dotnet the restore runs (DotnetHost.Resolve), and
    // `runDirectory` a directory of the caller's own, created before and
    // removed after the restore, and `packages` the load's packages
    // (ToolPackages.ForRun: the run folder, bound writable; the host root,
    // bound read-only).
    // `toolDirectory` is the running tool's own directory (#1369 S3-2:
    // bound read-only with the gate's installed tool folders beside it,
    // GateToolDirectories, so the restore cannot plant code the next run
    // executes). `workspace` is the profile workspace of a `--workspace` run (#1447,
    // ProfileWorkspaceBind: bound read-only and pinned), null outside
    // profile mode.
    public static BuildSandbox Plan(string bubblewrapPath, RestoreNetworkPrograms network, string repositoryRoot, string runDirectory, string dotnetPath, ToolPackages packages, string toolDirectory, string? workspace)
    {
        ArgumentNullException.ThrowIfNull(network);
        ToolSandboxRoots roots = ToolSandboxPlan.Resolve(bubblewrapPath, repositoryRoot, runDirectory, dotnetPath, packages, SandboxSubject);
        ToolPlanPaths paths = ToolSandboxPlan.ClosePaths(roots, toolDirectory, workspace, runFolderReadOnly: false, sandboxSubject: SandboxSubject);
        CreateHttpCacheDirectory(roots.Run);

        // The cold-home throwaways (ToolRestoreHome), decided last, once
        // every refusal above has passed; its own refusals come before it
        // creates anything.
        RestoreHome home = ToolRestoreHome.Prepare(roots.Home, roots.Run, paths.ReadOnly, paths.Writable);
        RestoreNetwork ownNetwork = RestoreNetwork.Prepare(network, roots.Run);
        return ToolSandboxPlan.Sandbox(bubblewrapPath, roots, paths.Mounts(home), SandboxSubject, ownNetwork);
    }

    // The empty HTTP cache in the run directory: a run directory that cannot
    // hold it (gone, read-only, a file in its place) is a refusal naming the
    // folder (#1384), not an unhandled IOException.
    private static void CreateHttpCacheDirectory(string runDirectory)
    {
        string httpCache = HttpCacheDirectory(runDirectory);
        try
        {
            _ = Directory.CreateDirectory(httpCache);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BuildSandboxException(
                $"the NuGet HTTP cache folder {httpCache} cannot be created: {ex.Message}; {SandboxSubject} has nowhere writable for it (decision 0009, #1384)", ex);
        }
    }
}
