using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The shared plumbing of the rows that plan the lint's restore and build sandboxes over a fixture tool directory
/// (<see cref="BuildSandboxPlanGateToolFoldersTests"/>, <see cref="BuildSandboxPlanToolPathFolderTests"/>,
/// <see cref="BuildSandboxPlanLocalStoreFolderTests"/>): where the running lint is (<see cref="AppContext.BaseDirectory"/>,
/// process wide, so those classes share one serial collection), the request and the two plans in the run's order, and the
/// prepared-home plans and the both-plans refusal the whole-folder rows (#1510, #1513) share (SYA1201).
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class GateToolFolderPlans
{
    // The AppContext data AppContext.BaseDirectory reads.
    public const string BaseDirectoryKey = "APP_CONTEXT_BASE_DIRECTORY";

    public const string NetCore = "/usr/share/dotnet";

    public const string Repo = "/work/repo";

    // Any path pins the plan lists: the bwrap the sandbox carries is stamped unchanged, never built by the plan (#951).
    public const string AnyBubblewrap = "/usr/bin/bwrap";

    // The gate's ids in the gate's order (GateToolDirectoriesTests pins the production list against the tool projects).
    private static readonly string[] _gateIds = ["sy11a.lint", "sy11a.arch", "sy11a.test", "sy11a.docs", "sy11a.git", "sy11a.opsec"];

    // Points AppContext.BaseDirectory at `toolDirectory`, the way the running lint reports it (a trailing separator).
    public static void RunFrom(string toolDirectory) => AppContext.SetData(BaseDirectoryKey, toolDirectory + Path.DirectorySeparatorChar);

    // `<packages>/<id>` for each gate id but the `installed` ones, in id order: the restore's placeholders (#1506), or with
    // none installed every id folder a plan made after them binds.
    public static string[] IdFolders(string packages, params string[] installed) =>
        [.. _gateIds.Where(id => !installed.Contains(id, StringComparer.Ordinal)).Select(id => Path.Combine(packages, id))];

    // Whether `root` lies under /tmp or /run, which the sandbox closes: the plans leave a gate store or a tool path there out.
    public static bool UnderAClosedTmpfs(string root) => BuildSandboxPlan.PathEqualsOrUnder(root, "/tmp") || BuildSandboxPlan.PathEqualsOrUnder(root, "/run");

    // The rows whose stores or tool paths lie in a temp root under /tmp or /run skip there (local-ci's TMPDIR,
    // ~/.cache/sy11a-ci/tmp, does not).
    public static void SkipWhenClosed(string root) =>
        Assert.SkipWhen(UnderAClosedTmpfs(root), "the temp root lies under /tmp or /run, which the sandbox closes; set TMPDIR elsewhere (local-ci does)");

    // The request over `packages` and `repository`: the target, the targets and the working directory (`<repository>/src`)
    // follow the repository.
    public static BuildRequest Request(string packages, string repository = Repo, bool selfPolicy = false)
    {
        return BuildRequestBuilder.Full(
            repository,
            NetCore + "/dotnet",
            new TrustRoots(packages, NetCore, sdkVersion: null, repository),
            target: repository + "/App.slnx",
            tempRoot: "/tmp/t",
            targetsPath: repository + "/bin/sy11a-lint.targets",
            workingDirectory: repository + "/src",
            selfPolicy: selfPolicy);
    }

    // The restore plan of `request` in `runDirectory` (over `home`, when the run prepared one).
    public static BuildSandbox Restore(BuildRequest request, string runDirectory, RestoreHome? home = null) =>
        BuildSandboxPlan.ForRestore(request, runDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs, home);

    // The restore plan and the build plan of `request`, in the run's order: the restore creates the placeholders the build
    // then finds.
    public static (BuildSandbox Restore, BuildSandbox Build) Plans(BuildRequest request, string runDirectory, RestoreHome? home = null)
    {
        BuildSandbox restore = Restore(request, runDirectory, home);
        return (restore, BuildSandboxPlan.For(request, runDirectory, AnyBubblewrap, home));
    }

    // A prepared $HOME at `homeFolder` and a request whose packages root lies under it (no writable root reaches it, so neither
    // plan binds its ids), over `repository`.
    public static (RestoreHome Home, BuildRequest Request) APreparedHome(string homeFolder, string repository = Repo)
    {
        string home = Directory.CreateDirectory(homeFolder).FullName;
        string packages = Directory.CreateDirectory(Path.Combine(home, ".nuget", "packages")).FullName;
        return (new RestoreHome(home, []), Request(packages, repository));
    }

    // The two plans over the prepared `home` (its packages root under it, not reached): the restore binds the home, the
    // runtime and `gate`; the build the home, its packages root, the runtime and `gate`.
    public static (BuildSandbox Restore, BuildSandbox Build) PlansBindingUnderTheHome(RestoreHome home, BuildRequest request, string runDirectory, string[] gate)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(request);
        (BuildSandbox restore, BuildSandbox build) = Plans(request, runDirectory, home);
        Assert.Equal([home.Home, NetCore, .. gate], restore.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Equal([home.Home, request.Trust.PackagesRoot, NetCore, .. gate], build.ReadOnlyPaths, StringComparer.Ordinal);
        return (restore, build);
    }

    // #1513: a prepared $HOME at `homeFolder` that makes the local store `store` a packages root the run knows: its
    // `.nuget/packages` (NuGet's default root, HostPackagesRoot.KnownRoots) is `store` itself when that is its spelling, else
    // a link to `store` (known roots compare by real path). No process-wide NUGET_PACKAGES is set.
    public static RestoreHome KnownThroughTheHome(string homeFolder, string store)
    {
        string defaultRoot = Path.Combine(homeFolder, ".nuget", "packages");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(defaultRoot)!);
        if (!string.Equals(defaultRoot, store, StringComparison.Ordinal))
        {
            _ = Directory.CreateSymbolicLink(defaultRoot, store);
        }

        return new RestoreHome(Directory.CreateDirectory(homeFolder).FullName, []);
    }

    // #1513: KnownThroughTheHome over `store`, and a request whose packages root `<home>/packages` lies under that home (no
    // writable root reaches it, so neither plan binds its ids), over `repository`.
    public static (RestoreHome Home, BuildRequest Request) APreparedHomeKnowing(string homeFolder, string store, string repository = Repo)
    {
        RestoreHome home = KnownThroughTheHome(homeFolder, store);
        string packages = Directory.CreateDirectory(Path.Combine(home.Home, "packages")).FullName;
        return (home, Request(packages, repository));
    }

    // #1513: the refusal of the local store `store`, which is no packages root a run over `packages` and `home` knows, in a
    // sandbox's words. The known roots are HostPackagesRoot.KnownRoots' (the process's NUGET_PACKAGES and profile included,
    // so the text holds whatever the run's environment is), real paths, each once, empty and relative ones skipped.
    public static Func<string, string> UnknownStoreRefusal(string store, string packages, string? home)
    {
        string[] known =
        [
            .. HostPackagesRoot.KnownRoots(packages, home)
                .OfType<string>()
                .Where(root => root.Length > 0 && Path.IsPathFullyQualified(root))
                .Select(root => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)))
                .Select(root => PathHelper.ResolveFinal(root) is { Length: > 0 } real ? real : root)
                .Distinct(StringComparer.Ordinal),
        ];
        string named = known.Length is 0 ? "none" : string.Join(", ", known);
        return subject =>
            $"the gate's local tool store {store} is not a NuGet packages root the run knows (the known roots: {named}); a global or --tool-path layout launched as dotnet <dll> through a link at .store reads as a local one, so {subject} cannot tell where the gate's launchers and store lie to keep them read-only; restore the tool into one of the known roots, or run the gate with NUGET_PACKAGES set to that store (decision 0009, #1513)";
    }

    // #1513: the refusal of the local store `store` that is or contains the writable root `writable`, in a sandbox's words.
    public static string LocalStoreCoveringRefusal(string store, string writable, string subject) =>
        $"the gate's local tool store {store} is or contains the writable root {writable}; {subject} cannot keep the gate's tool folders in it read-only without closing that root (decision 0009, #1513)";

    // The two plans with no prepared $HOME over the packages root `packages` (outside any home: the restore binds it writable
    // and creates its placeholders), their read-only lists checked: the runtime, `gate`, then every gate id folder of
    // `packages`, the build's with `packages` itself first.
    public static (BuildSandbox Restore, BuildSandbox Build) PlansWithNoHome(string packages, string runDirectory, string[] gate)
    {
        (BuildSandbox restore, BuildSandbox build) = Plans(Request(packages), runDirectory);
        Assert.Equal([NetCore, .. gate, .. IdFolders(packages)], restore.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Equal([packages, NetCore, .. gate, .. IdFolders(packages)], build.ReadOnlyPaths, StringComparer.Ordinal);
        return (restore, build);
    }

    // Both plans of `request` refuse, each with `refusal` in its own words ("the restore sandbox", "the build sandbox"), and
    // the restore creates none of the placeholders of `packages`.
    public static void AssertRefusedByBoth(BuildRequest request, string runDirectory, RestoreHome? home, Func<string, string> refusal, string packages)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        BuildSandboxException restore = Assert.Throws<BuildSandboxException>(() => Restore(request, runDirectory, home));
        BuildSandboxException build = Assert.Throws<BuildSandboxException>(() => BuildSandboxPlan.For(request, runDirectory, AnyBubblewrap, home));

        Assert.Equal(refusal("the restore sandbox"), restore.Message, StringComparer.Ordinal);
        Assert.Equal(refusal("the build sandbox"), build.Message, StringComparer.Ordinal);
        string[] placeholders = IdFolders(packages);
        Assert.NotEmpty(placeholders);
        Assert.All(placeholders, folder => Assert.False(Path.Exists(folder), folder));
    }
}
