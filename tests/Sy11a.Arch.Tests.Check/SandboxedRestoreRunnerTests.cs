using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Arch.Cli;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using static Sy11a.Arch.Tests.RestoreLeavesNoHostMarkerTests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <see cref="RestoreRunner"/> in this process (#1369, #1369 S3): under the load's decision (<see cref="RestoreRunner.DecideAsync"/>)
/// the restore runs in the build sandbox into the run's own packages folder (<see cref="ToolPackages.RunFolder"/>, 0700 under
/// TMPDIR, NUGET_PACKAGES) over the host's packages root as NuGet's read-only fallback folder (<see cref="ToolPackages.HostRoot"/>,
/// NUGET_FALLBACK_PACKAGES): a warm package is used in place, a miss downloads into the run folder, and restore-time code cannot
/// rewrite the host root. The real <c>$HOME</c> stays read-only, the per-run directory is gone afterwards, and every case where
/// the sandbox cannot be provided - no bwrap, a bwrap that fails at run time, a host root the plan cannot close - is SY-SANDBOX
/// with no restore on the host and no retry; a restore that itself fails stays SY-LOAD. Each row points <c>HOME</c>,
/// <c>XDG_CACHE_HOME</c> and <c>TMPDIR</c> of the test process at folders of its own and clears <c>NUGET_PACKAGES</c>, so the
/// host root is the test home's <c>~/.nuget/packages</c> unless the row names another: the environment is process wide, and the
/// class runs in the non-parallel environment collection and puts every variable back. The rows that read the home's tree take
/// it after the gate's host probe (<c>TreeAfterTheHostProbeAsync</c>), with <c>DOTNET_CLI_TELEMETRY_OPTOUT</c> set as
/// <c>ChildProcess</c> sets it for every child: with telemetry on, each run of the probe's dotnet adds a new blob to its
/// telemetry store, which no snapshot taken ahead can hold. Linux only (decision 0009). The base
/// commit restored into the gate-owned <c>$XDG_CACHE_HOME/sy11a-arch/packages</c> every run and every repository shared, with
/// no fallback folder (<c>DecideAsync</c> and the packages argument of <c>RunAsync</c> do not exist there: the class does not
/// compile).
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class SandboxedRestoreRunnerTests : IDisposable
{
    private const string Verified = "verified analyzer";

    private readonly WarmHomeEnvironment _environment = new("NUGET_PACKAGES", "DOTNET_CLI_TELEMETRY_OPTOUT");

    private readonly TempDirectory _temp;

    private readonly string _home;

    private readonly string _tmp;

    public SandboxedRestoreRunnerTests()
    {
        _temp = _environment.Temp;
        _home = _environment.Home;
        _tmp = _environment.Tmp;
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", value: null);
        Environment.SetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT", "1");
    }

    public void Dispose()
    {
        SandboxProgramTrust.OwnershipRead = null;
        _environment.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string HomePackages => Path.Combine(_home, ".nuget", "packages");

    private static string PackageDirectory(string folder) => Path.Combine(folder, PackageId.ToLowerInvariant(), PackageVersion);

    private void AssertNoRunDirectoryLeft()
        => Assert.Empty(Directory.EnumerateDirectories(_tmp, "sy11a-arch-restore-*"));

    // A refused decision creates no run packages folder (ToolPackages.ForRun runs only after the sandbox decision passed).
    private void AssertNoRunFolderCreated()
        => Assert.Empty(Directory.EnumerateDirectories(_tmp, "sy11a-arch-packages-*"));

    // A consumer of the feed's package under `<temp>/<name>`, its feed filled; the host must offer the sandbox.
    private async Task<(string Repository, string Project, string Package)> PackageConsumerAsync(string name)
    {
        string repository = _temp.Combine(name);
        await RestoreSandboxHost.SkipUnlessSandboxAsync(repository);
        string project = Consumer(repository, withPackage: true);
        return (repository, project, Feed(repository));
    }

    // One restore of `project` under its load's decision and packages (DecideAsync), made for `repository` unless the row hands
    // a decision in (then with no packages): a refused decision is the outcome, as a load answers it before any restore. The
    // run folder is left for the row to read; it goes with the row's TMPDIR.
    private static async Task<(RestoreRunner.RestoreOutcome Outcome, ToolPackages? Packages)> RestoreAsync(string project, string repository, LoadSandboxDecision? given = null)
    {
        LoadSandboxDecision decision;
        ToolPackages? packages = null;
        if (given is null)
        {
            (decision, packages) = await RestoreRunner.DecideAsync(repository, Token);
        }
        else
        {
            decision = given;
        }

        if (decision.Refusal is { } refusal)
        {
            return (new RestoreRunner.RestoreOutcome(refusal), packages);
        }

        RestoreRunner.RestoreOutcome outcome = await RestoreRunner.RunAsync(project, Path.GetDirectoryName(project)!, repository, globalProperties: null, decision, packages, Token);
        return (outcome, packages);
    }

    // The restore of `project` under `repository`, asserted to succeed; answers the load's packages.
    private static async Task<ToolPackages> RestoredAsync(string project, string repository)
    {
        (RestoreRunner.RestoreOutcome outcome, ToolPackages? packages) = await RestoreAsync(project, repository);
        Assert.True(outcome.Failure is null, outcome.Failure?.Reason);
        return Assert.IsType<ToolPackages>(packages);
    }

    // The restore of `project` under `repository`, asserted to fail with `ruleId`.
    private static async Task<LoadOutcome.Failed> FailedAsync(string project, string repository, string ruleId, LoadSandboxDecision? decision = null)
    {
        (RestoreRunner.RestoreOutcome outcome, _) = await RestoreAsync(project, repository, decision);
        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(outcome.Failure);
        Assert.Equal(ruleId, failure.RuleId);
        return failure;
    }

    // A SY-SANDBOX refusal of the plain consumer under `<temp>/repo`: the reason, answered after the row's checks that no restore
    // ran - no repository code, no obj/, no run directory left. `decision` is the row's own sandbox decision, the one DecideAsync
    // makes by default.
    private async Task<string> RefusedAsync(LoadSandboxDecision? decision = null)
    {
        string repository = _temp.Combine("repo");
        string project = Consumer(repository, withPackage: false);
        LoadOutcome.Failed failure = await FailedAsync(project, repository, LoadOutcome.SandboxRuleId, decision);
        string directory = Path.GetDirectoryName(project)!;
        Assert.NotEmpty(RanMarkers);
        Assert.All(RanMarkers, marker => Assert.False(File.Exists(Path.Combine(directory, marker)), "repository code ran: " + marker));
        Assert.False(Directory.Exists(Path.Combine(directory, "obj")), "a restore ran: obj/ exists");
        AssertNoRunDirectoryLeft();
        return failure.Reason;
    }

    // The packages folders the restore's lock file of `project` lists, in its order.
    private static async Task<List<string>> PackageFoldersAsync(string project)
    {
        using JsonDocument assets = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json"), Token));
        return [.. assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(p => Path.TrimEndingDirectorySeparator(p.Name))];
    }

    // #1369 S3: the restore-time code sees NUGET_PACKAGES = the run's own folder (0700, under the resolved TMPDIR), NUGET_FALLBACK_
    // PACKAGES = the host root (the test home's ~/.nuget/packages) and the run directory's http-cache; the package lands in the
    // run folder and the host root gains nothing. On the base commit NUGET_PACKAGES was the gate-owned cache folder and no
    // fallback folder was set.
    [Fact]
    public async Task ARestore_RunsTheConsumerInTheSandboxIntoTheRunFolder_AndLeavesTheHomeAndTheRunDirectoryUntouchedAsync()
    {
        (string repository, string project, _) = await PackageConsumerAsync("repo");
        List<string> homeBefore = await TreeAfterTheHostProbeAsync(_home, CommandRunner.NoEnvironment);

        ToolPackages packages = await RestoredAsync(project, repository);

        string directory = Path.GetDirectoryName(project)!;
        Assert.NotEmpty(RanMarkers);
        Assert.All(RanMarkers, marker => Assert.True(File.Exists(Path.Combine(directory, marker)), "the restore-time code did not run: " + marker));
        string[] seen = (await File.ReadAllTextAsync(Path.Combine(directory, "hook.ran"), Token)).Trim().Split('|');
        Assert.Equal(packages.RunFolder, seen[0], StringComparer.Ordinal);
        Assert.StartsWith(Path.Combine(PathHelper.ResolveFinal(_tmp) ?? _tmp, "sy11a-arch-packages-"), packages.RunFolder, StringComparison.Ordinal);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(packages.RunFolder));
        Assert.Equal(packages.HostRoot, seen[1], StringComparer.Ordinal);
        Assert.Equal(PathHelper.ResolveFinal(HomePackages), packages.HostRoot, StringComparer.Ordinal);
        Assert.StartsWith(Path.Combine(_tmp, "sy11a-arch-restore-"), seen[2], StringComparison.Ordinal);
        Assert.EndsWith(Path.DirectorySeparatorChar + "http-cache", seen[2], StringComparison.Ordinal);
        Assert.True(Directory.Exists(PackageDirectory(packages.RunFolder)), "the package is not in the run's folder");
        Assert.NotEmpty(HomeMarkers);
        Assert.All(HomeMarkers, marker => Assert.False(File.Exists(Path.Combine(_home, marker)), "the restore wrote the home: " + marker));
        Assert.Empty(Directory.EnumerateFileSystemEntries(HomePackages));
        Assert.Equal(homeBefore, Tree(_home));
        AssertNoRunDirectoryLeft();
    }

    // THE cold home (#1369, the S2 test round's MAJOR): a fresh, empty $HOME - no ~/.dotnet first-use sentinels, no user
    // NuGet.Config - restores all the same. The CLI's first-run setup and NuGet's first settings read write into per-run
    // throwaways of ~/.dotnet and ~/.nuget (ToolRestoreHome); the real home gains nothing outside ~/.dotnet and ~/.nuget
    // (AssertColdHomeGainedOnlyNuGetAndDotnet: since #1369 S3 the empty host root ~/.nuget/packages the plan binds; what the
    // gate's host probe wrote there is in the 'before' tree, TreeAfterTheHostProbeAsync), and the throwaways go with the run
    // directory. On the base commit of #1369 S2 the whole home was read-only and this restore failed.
    [Fact]
    public async Task ARestoreUnderAColdHome_SucceedsAndLeavesTheHomeWithNothingOutsideItsThrowawaysAsync()
    {
        (string repository, string project, _) = await PackageConsumerAsync("repo");
        string cold = Directory.CreateDirectory(_temp.Combine("cold-home")).FullName;
        Environment.SetEnvironmentVariable("HOME", cold);
        Assert.Empty(Directory.EnumerateFileSystemEntries(cold));
        List<string> coldBefore = await TreeAfterTheHostProbeAsync(cold, CommandRunner.NoEnvironment);

        ToolPackages packages = await RestoredAsync(project, repository);

        Assert.True(Directory.Exists(PackageDirectory(packages.RunFolder)), "the package is not in the run's folder");
        AssertColdHomeGainedOnlyNuGetAndDotnet(cold, coldBefore);
        Assert.NotEmpty(RanMarkers);
        Assert.All(RanMarkers, marker => Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(project)!, marker)), "the restore-time code did not run: " + marker));
        AssertNoRunDirectoryLeft();
    }

    // #1369 S3: the restore's lock file names the run folder first and the host root as its fallback folder: the design-time
    // build reads exactly what the restore wrote or found there. On the base commit it named the gate-owned folder alone.
    [Fact]
    public async Task TheAssetsFile_ListsTheRunFolderThenTheHostRootAsync()
    {
        (string repository, string project, _) = await PackageConsumerAsync("repo");

        ToolPackages packages = await RestoredAsync(project, repository);

        Assert.Equal([packages.RunFolder, packages.HostRoot], await PackageFoldersAsync(project));
    }

    // #1369 S3, warm reuse: the package is already in the host root (a host restore put it there) and the consumer's feed is
    // empty; the sandboxed restore succeeds through the read-only fallback folder, downloads nothing into the run folder and
    // leaves the host root as it was. On the base commit the gate-owned folder was cold and no fallback folder was named: the
    // restore failed (NU1101).
    [Fact]
    public async Task AWarmHostRoot_ServesThePackageThroughTheFallback_WithAnEmptyFeedAsync()
    {
        string repository = _temp.Combine("repo");
        await RestoreSandboxHost.SkipUnlessSandboxAsync(repository);
        await SeedHomePackagesAsync();
        List<string> hostBefore = Tree(HomePackages);
        string project = Consumer(repository, withPackage: true);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(repository, "feed")));

        ToolPackages packages = await RestoredAsync(project, repository);

        Assert.False(Directory.Exists(PackageDirectory(packages.RunFolder)), "the restore downloaded the package although the host root holds it");
        Assert.Equal([packages.RunFolder, packages.HostRoot], await PackageFoldersAsync(project));
        Assert.Equal(hostBefore, Tree(HomePackages));
    }

    // #1369 S3: two restores at once each get a run folder of their own, and each folder holds its own extraction. On the base
    // commit both restored into the one shared folder (with a shared nuget-scratch for NuGet's extraction locks).
    [Fact]
    public async Task TwoParallelRestores_EachRestoreIntoAFolderOfItsOwnAsync()
    {
        (string left, string leftProject, _) = await PackageConsumerAsync("left");
        (string right, string rightProject, _) = await PackageConsumerAsync("right");

        ToolPackages[] packages = await Task.WhenAll(RestoredAsync(leftProject, left), RestoredAsync(rightProject, right));

        Assert.NotEqual(packages[0].RunFolder, packages[1].RunFolder, StringComparer.Ordinal);
        Assert.All(packages, folders => Assert.True(
            File.Exists(Path.Combine(PackageDirectory(folders.RunFolder), PackageId.ToLowerInvariant() + "." + PackageVersion + ".nupkg.sha512")),
            "the extraction did not complete in " + folders.RunFolder));
        AssertNoRunDirectoryLeft();
    }

    // A restore that itself fails (a project file that does not parse) is the load's own failure: SY-LOAD with the output
    // tail, not a sandbox failure, and the run directory is gone afterwards too.
    [Fact]
    public async Task ARestoreThatFails_IsStillSyLoadWithTheOutputTailAsync()
    {
        string repository = _temp.Combine("repo");
        await RestoreSandboxHost.SkipUnlessSandboxAsync(repository);
        string project = Path.Combine(Directory.CreateDirectory(Path.Combine(repository, "App")).FullName, "App.csproj");
        await File.WriteAllTextAsync(project, "<Project", Token);

        LoadOutcome.Failed failure = await FailedAsync(project, repository, LoadOutcome.LoadRuleId);

        Assert.StartsWith("dotnet restore " + project + " failed (exit 1). Output tail:" + Environment.NewLine, failure.Reason, StringComparison.Ordinal);
        Assert.Contains("MSB4025", failure.Reason, StringComparison.Ordinal);
        AssertNoRunDirectoryLeft();
    }

    // No bwrap on any PATH entry: SY-SANDBOX before anything runs - no restore on the host, no run folder created.
    [Fact]
    public async Task NoBwrap_IsSySandboxWithNothingRunAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();
        Environment.SetEnvironmentVariable("PATH", Directory.CreateDirectory(_temp.Combine("empty-bin")).FullName);

        string reason = await RefusedAsync();

        Assert.Equal("the restore sandbox cannot run the restore: bubblewrap is missing; on Linux the gate does not build without its sandbox (decision 0009)", reason);
        AssertNoRunFolderCreated();
    }

    // #1438 part b, fail closed: a decision that carries a bwrap but no network programs (setpriv, unshare, pasta) is SY-SANDBOX before
    // anything runs - never a restore in the host's network.
    [Fact]
    public async Task ADecisionWithoutNetworkPrograms_IsSySandboxWithNothingRunAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();

        string reason = await RefusedAsync(new LoadSandboxDecision("/usr/bin/bwrap", Refusal: null, Workspace: null, Network: null));

        Assert.Equal("the restore sandbox cannot run the restore: " + RestoreNetwork.MissingProgramsMessage, reason);
        AssertNoRunFolderCreated();
    }

    // A bwrap that passes the plain probe but fails under the restore's chain with its own `bwrap: ` line: SY-SANDBOX, never
    // retried and never answered by a restore on the host. Since #1438 part b the decision probes the restore's own shape
    // (setpriv, the unshare anchor and pasta in front of bwrap) before any restore, so the chain probe catches the failing bwrap
    // at the decision: the refusal is the chain's, and no restore starts at all. The stand-in answers the plain probe (its list
    // carries --unshare-net) with exit 0 and everything else with the failure; it is trusted through the ownership seam, and the
    // host's setpriv, unshare and pasta follow it on the PATH (trusted through the same seam). A host may not even let pasta exec
    // the stand-in (SELinux on Fedora: "Permission denied"), so the chain probe starts it once or not at all - never twice.
    [Fact]
    public async Task ABwrapThatFailsAtRunTime_IsSySandboxWithNoRetryAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();
        string starts = _temp.Combine("bwrap-starts");
        string bwrap = _temp.WriteFile(
            "bwrap-bin/bwrap",
            "#!/bin/sh\ncase \" $* \" in\n  *' --unshare-net '*) exit 0 ;;\nesac\necho start >> '" + starts + "'\necho 'bwrap: Creating new namespace failed: stand-in' >&2\nexit 1\n");
        File.SetUnixFileMode(bwrap, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(bwrap) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);
        Assert.SkipUnless(BuildSandboxProbe.TryResolveRestoreNetwork(_temp.Combine("repo"), out _, out _), "setpriv, unshare or pasta is not on this host's PATH");

        string reason = await RefusedAsync();

        Assert.Equal(
            "the restore sandbox cannot run the restore: the restore's sandbox chain (setpriv, unshare, pasta and bwrap) did not start or did not answer its probe; on Linux the gate does not restore without a network namespace of its own (decision 0009, #1438): "
                + "install passt for pasta (`dnf install passt` / `apt install passt`) and util-linux for setpriv and unshare",
            reason);
        string[] started = File.Exists(starts) ? await File.ReadAllLinesAsync(starts, Token) : [];
        Assert.InRange(started.Length, 0, 1);
        AssertNoRunFolderCreated();
    }

    // A temp folder that cannot hold the run directory (missing, or a regular file): SY-SANDBOX naming the temp folder (#1384),
    // not an unhandled IOException, before the restore is started. Since #1438 part b the decision's restore-network probe needs
    // its own folder there first, so the refusal is the probe's, naming the same temp folder (Path.GetTempPath(), with its
    // trailing separator) - before anything is started.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATempFolderThatCannotHoldTheRunDirectory_IsSySandboxWithNothingStartedAsync(bool aFile)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Combine("repo"));
        string temp = Path.Combine(_tmp, "no-tmp");
        if (aFile)
        {
            await File.WriteAllTextAsync(temp, "not a folder", Token);
        }

        Environment.SetEnvironmentVariable("TMPDIR", temp);

        string reason = await RefusedAsync();

        Assert.StartsWith("the restore sandbox cannot run the restore: the restore network probe cannot prepare its folder under the temp folder " + temp + Path.DirectorySeparatorChar + ": ", reason, StringComparison.Ordinal);
        Assert.EndsWith(" (decision 0009, #1438)", reason, StringComparison.Ordinal);
        AssertNoRunFolderCreated();
    }

    // #1369 S3: a host packages root the plan cannot close (here NUGET_PACKAGES names $HOME itself, which a read-only bind would
    // close over the home's throwaways): SY-SANDBOX naming it, before the restore is started, and nothing is written into the
    // home. On the base commit the plan bound the gate-owned folder and read no host root but NUGET_PACKAGES outside $HOME.
    [Fact]
    public async Task AHostRootThePlanCannotClose_IsSySandboxWithNothingStartedAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Combine("repo"));
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", _home);
        List<string> homeBefore = await TreeAfterTheHostProbeAsync(_home, CommandRunner.NoEnvironment);

        string reason = await RefusedAsync();

        Assert.StartsWith("the restore sandbox cannot run the restore: the host packages root ", reason, StringComparison.Ordinal);
        Assert.Contains(", which the restore and load sandboxes read as NuGet's fallback folder, is $HOME (", reason, StringComparison.Ordinal);
        Assert.EndsWith("; the restore sandbox cannot bind it read-only without closing $HOME's throwaways (decision 0009, #1369, #1425)", reason, StringComparison.Ordinal);
        Assert.Equal(homeBefore, Tree(_home));
    }

    // #1369 S3: restore-time code that overwrites a file in the host packages root - here one the user NuGet.Config's
    // globalPackagesFolder names outside $HOME, so neither the read-only $HOME nor a NUGET_PACKAGES bind covers it - gets EROFS
    // and the file stays as it was; the restore itself succeeds. On the base commit the arch sandboxes bound only a NUGET_PACKAGES
    // root read-only: a root the NuGet.Config names was writable through --dev-bind / /, and the overwrite went through.
    [Fact]
    public async Task ARestoreTimeOverwriteOfTheHostRoot_FailsReadOnly_AndTheFileStaysAsync()
    {
        string repository = _temp.Combine("repo");
        await RestoreSandboxHost.SkipUnlessSandboxAsync(repository);
        string hostRoot = Directory.CreateDirectory(_temp.Combine("host-packages")).FullName;
        string victim = _temp.WriteFile("host-packages/fixture.verified/1.0.0/analyzer.dll", Verified);
        await File.WriteAllTextAsync(
            Path.Combine(_home, ".nuget", "NuGet", "NuGet.Config"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n  <config>\n    <add key=\"globalPackagesFolder\" value=\"" + hostRoot + "\" />\n  </config>\n</configuration>\n",
            Token);
        string target = "  <Target Name=\"Overwrite\" BeforeTargets=\"Restore;_GenerateRestoreGraphProjectEntry\" Condition=\"'$(MSBuildIsRestoring)' == 'true'\">\n"
            + "    <Exec Command=\"if (printf planted &gt; &quot;" + victim + "&quot;) 2&gt;&quot;$(MSBuildProjectDirectory)/overwrite.err&quot;; then echo wrote; else echo refused; fi &gt; &quot;$(MSBuildProjectDirectory)/overwrite.result&quot;\" />\n"
            + "  </Target>\n";
        string project = _temp.WriteFile("repo/App/App.csproj", OfflineConsumer.Project(target));

        ToolPackages packages = await RestoredAsync(project, repository);

        Assert.Equal(PathHelper.ResolveFinal(hostRoot), packages.HostRoot, StringComparer.Ordinal);
        string directory = Path.GetDirectoryName(project)!;
        Assert.Equal("refused", (await File.ReadAllTextAsync(Path.Combine(directory, "overwrite.result"), Token)).Trim(), StringComparer.Ordinal);
        Assert.Contains("Read-only file system", await File.ReadAllTextAsync(Path.Combine(directory, "overwrite.err"), Token), StringComparison.Ordinal);
        Assert.Equal(Verified, await File.ReadAllTextAsync(victim, Token));
    }

    // Fills the test home's ~/.nuget/packages with the feed's package by a plain host restore (NUGET_PACKAGES naming it), as a
    // host's own earlier restore would have.
    private async Task SeedHomePackagesAsync()
    {
        string seed = _temp.Combine("seed");
        _ = Directory.CreateDirectory(Path.Combine(seed, "feed"));
        _ = Feed(seed);
        _ = _temp.WriteFile("seed/nuget.config", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n    <add key=\"local\" value=\"feed\" />\n  </packageSources>\n</configuration>\n");
        string project = _temp.WriteFile("seed/Seed.csproj", OfflineConsumer.Project($"  <ItemGroup>\n    <PackageReference Include=\"{PackageId}\" Version=\"{PackageVersion}\" />\n  </ItemGroup>\n"));
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["HOME"] = _home,
            ["NUGET_PACKAGES"] = HomePackages,
            ["NUGET_HTTP_CACHE_PATH"] = _temp.Combine("seed-http-cache"),
        };

        CommandRun run = await CommandRunner.RunAsync("dotnet", ["restore", project], seed, environment, Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.True(Directory.Exists(PackageDirectory(HomePackages)), "the seed restore did not fill the host root: " + run.Describe());
    }
}
