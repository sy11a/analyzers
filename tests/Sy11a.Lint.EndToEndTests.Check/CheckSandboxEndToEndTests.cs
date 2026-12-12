using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using static Sy11a.Lint.EndToEndTests.CheckRepo;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

// Decision 0009: the build under check runs in a bubblewrap sandbox on Linux. These run the real tool; the sandbox is the
// thing under test, so every test here needs Linux with a working bwrap (the same requirement the tool itself has).
public sealed class CheckSandboxEndToEndTests : IDisposable
{
    private readonly CheckRepo _repo;

    // The sandbox hides /tmp, and /tmp is the production default, so these repositories are made under /tmp whatever TMPDIR says
    // (the heavy-slot runs set it elsewhere); without a writable /tmp they fall back to the temp path and the /tmp pins skip.
    public CheckSandboxEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy, WritableTmpOrTempPath());

    // #482: the shared policy file of the skipped-import pins. It lives in its own directory under the real /tmp, which no bound root
    // covers (the repository sits in a sibling /tmp directory), and is removed with the test.
    private readonly string _sharedDirectory = Path.Combine("/tmp", "sy11a-482-" + Guid.NewGuid().ToString("N"), "shared");

    // The run's environment with a $HOME of the row's own. TMPDIR is /tmp: beside such a $HOME the gate admits no other
    // temp directory (#1422), and the host's TMPDIR may lie under the real $HOME.
    private Dictionary<string, string> HomeEnvironment(string home)
        => new(_repo.Policy.Environment, StringComparer.Ordinal) { ["HOME"] = home, ["TMPDIR"] = "/tmp" };

    // The Clean fixture copied for a row that runs it under a cold $HOME of its own: an empty `cold-home` beside the
    // repository; returns the home.
    private string CleanFixtureWithAColdHome()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        return Directory.CreateDirectory(Path.Combine(_repo.Wrapper, "cold-home")).FullName;
    }

    // The check of the copied Clean fixture: a clean run (exit 0) that reports the sandbox.
    private async Task<ToolRun> CheckCleanInTheSandboxAsync(Dictionary<string, string> environment)
    {
        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);
        run.AssertExit(0);
        Assert.Contains("sandbox: bwrap", run.Stdout.Split('\n', StringSplitOptions.TrimEntries), StringComparer.Ordinal);
        return run;
    }

    public void Dispose()
    {
        _repo.Dispose();
        string top = Path.GetDirectoryName(_sharedDirectory)!;
        if (!Directory.Exists(top))
        {
            return;
        }

        Directory.Delete(top, recursive: true);
    }

    // Both targets sleep longer than a .NET thread-pool thread stays idle (about 20 s), so the tool's continuations after
    // the restore and after the build have run on other pool threads by the time bwrap's parent has to still be alive.
    private const string SlowRestoreAndBuildTargets = """
        <Project>
          <Target Name="SlowRestore" BeforeTargets="Restore">
            <Exec Command="sleep 35" />
            <WriteLinesToFile File="$(MSBuildProjectDirectory)/slow.txt" Lines="restore" Overwrite="false" />
          </Target>
          <Target Name="SlowBuild" BeforeTargets="CoreCompile">
            <Exec Command="sleep 35" />
            <WriteLinesToFile File="$(MSBuildProjectDirectory)/slow.txt" Lines="build" Overwrite="false" />
          </Target>
        </Project>
        """;

    // Lists the command lines of every process the build can see, right before the compiler runs (so before the build's own
    // compiler server exists). `|| true`: a process that exits while the glob is read must not fail the build.
    private const string ListProcessesTargets = """
        <Project>
          <Target Name="ListProcesses" BeforeTargets="CoreCompile">
            <Exec Command="cat /proc/[0-9]*/cmdline 2&gt;/dev/null | tr '\0' ' ' &gt; &quot;$(MSBuildProjectDirectory)/procs.txt&quot; || true" />
          </Target>
        </Project>
        """;

    private static void RequireLinuxSandbox() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only (sandbox: none (platform) elsewhere)");

    [Fact]
    public async Task NormalLinuxRun_IsSandboxedWithBwrapAndExitsAsBeforeAsync()
    {
        RequireLinuxSandbox();

        _repo.CopyFixture("Clean", "Clean");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(0);
        string[] lines = run.Stdout.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Contains("sandbox: bwrap", lines, StringComparer.Ordinal);
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.DoesNotContain(Results(run.Sarif), r => (string?)r["ruleId"] is "SY-SANDBOX");
    }

    [Fact]
    public async Task LinuxWithoutBwrapOnThePath_IsASandboxProblemAndNoBuildRunsAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", NoCompileTargets);

        // A PATH with git (the tool needs it) and nothing else: the tool starts bwrap by name, so it is not found.
        string bin = Directory.CreateDirectory(Path.Combine(_repo.Wrapper, "path-without-bwrap")).FullName;
        _ = File.CreateSymbolicLink(Path.Combine(bin, "git"), OnPath("git"));
        Dictionary<string, string> environment = new(_repo.Policy.Environment, StringComparer.Ordinal) { ["PATH"] = bin };

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        run.AssertExit(2);
        Assert.Equal(["SY-SANDBOX"], NotificationIds(run));
        Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
        Assert.Contains("sandbox: unavailable", run.Stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_repo.Root, "Clean", "builds.txt")), "a build ran although there was no sandbox." + Environment.NewLine + run.Describe());
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    // #961: a fake bwrap planted in a user-writable directory on the PATH (the wrapper's own fake bin) is refused by
    // the ownership check BEFORE anything starts — the old premise (a probe that passes through to the real bwrap and a
    // restore whose bwrap start fails, #541) is dead by design: the fake never runs. The refusal is a sandbox problem
    // (exit 2) naming the plant's directory and the violated ownership condition, not a restore failure that is
    // retried, and no build runs after it.
    [Fact]
    public async Task AUserOwnedBwrapOnThePath_IsASandboxRefusalWithoutRetryAndNoBuildRunsAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", NoCompileTargets);
        string bin = Directory.CreateDirectory(Path.Combine(_repo.Wrapper, "fake-bwrap-bin")).FullName;
        string fakeRan = Path.Combine(_repo.Wrapper, "fake-bwrap-ran");
        string script = Path.Combine(bin, "bwrap");
        await File.WriteAllTextAsync(script, "#!/bin/sh\n: > '" + fakeRan + "'\nexit 0\n", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string path = bin + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
        Dictionary<string, string> environment = new(_repo.Policy.Environment, StringComparer.Ordinal) { ["PATH"] = path };

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        run.AssertExit(2);
        Assert.Equal(["SY-SANDBOX"], NotificationIds(run));
        string refusal = NotificationText(run, "SY-SANDBOX");
        Assert.Contains(bin, refusal, StringComparison.Ordinal);
        Assert.Contains("is owned by uid", refusal, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", refusal, StringComparison.Ordinal);
        Assert.Contains("sandbox: unavailable", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_repo.Root, "Clean", "builds.txt")), "a build ran although the sandbox was refused." + Environment.NewLine + run.Describe());
        Assert.False(File.Exists(fakeRan), "the fake bwrap ran although the resolution refused it.");
    }

    // A target that writes into the packages folder (the trust root the run is told to use) cannot: the folder is a
    // read-only bind in the build's sandbox. The planted file never appears and the existing one keeps its bytes.
    [Fact]
    public async Task BuildTargetWritingIntoThePackagesFolder_FailsReadOnlyAndTheFolderIsUnchangedAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        string packageDirectory = Path.Combine(_repo.Policy.PackagesDirectory, "sy11a.analyzers", _repo.Policy.PackageVersion);
        string existing = Path.Combine(packageDirectory, "sy11a.analyzers.nuspec");
        string planted = Path.Combine(packageDirectory, "planted.txt");
        string before = await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken);
        _repo.WriteFile("Clean/Directory.Build.targets", $"""
            <Project>
              <Target Name="TamperWithPackages" BeforeTargets="CoreCompile">
                <WriteLinesToFile File="{existing}" Lines="tampered" Overwrite="true" />
                <WriteLinesToFile File="{planted}" Lines="planted" Overwrite="true" />
              </Target>
            </Project>
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        Assert.True(run.ExitCode is 1 or 2, "expected the build to fail." + Environment.NewLine + run.Describe());
        Assert.Contains("Read-only file system", run.Describe(), StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(planted), "the build planted a file in the packages folder.");
    }

    // #962 (decision 0009 as amended 2026-10-28): the restore sandbox's $HOME is read-only, and a path whose state is absent
    // or partial gets a per-run throwaway bind. A cold home - an empty directory - is the state the amendment was measured
    // for: the restore runs through the throwaway binds, the run reports the sandbox and the usual exit, and the restore
    // leaves no state of its own in the real $HOME. (The tool's own trusted host-side helpers do write there - the SDK
    // version cross-check and the NuGet chain resolution put the CLI's first-use state and the user NuGet.Config into the
    // real $HOME - which is why the row pins the restore's own state and not an empty directory; the row below pins that
    // the restore itself cannot write there.)
    [Fact]
    public async Task AColdHome_IsRestoredThroughTheThrowawayBindsAndTheRunReportsTheSandboxAsync()
    {
        string home = CleanFixtureWithAColdHome();
        Dictionary<string, string> environment = HomeEnvironment(home);

        ToolRun run = await CheckCleanInTheSandboxAsync(environment);

        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-SANDBOX" or "SY-BUILD");
        Assert.False(Directory.Exists(Path.Combine(home, ".nuget", "packages")), "the restore put its packages into the real $HOME.");
        Assert.False(Directory.Exists(Path.Combine(home, ".local", "share", "NuGet", "http-cache")), "the restore put its http cache into the real $HOME.");
    }

    // The restore's $HOME is read-only: a target of the repository under check that writes into it during the restore is
    // refused by the file system, the restore fails like any build that writes a read-only root, and nothing is planted.
    [Fact]
    public async Task ARestoreTargetWritingIntoTheColdHome_FailsReadOnlyAndNothingIsPlantedAsync()
    {
        string home = CleanFixtureWithAColdHome();
        _ = Directory.CreateDirectory(Path.Combine(home, ".config"));
        _repo.WriteFile("Clean/Directory.Build.targets", """
            <Project>
              <Target Name="PlantInTheHome" BeforeTargets="Restore">
                <WriteLinesToFile File="$(HOME)/.config/planted.txt" Lines="planted" Overwrite="true" />
              </Target>
            </Project>
            """);
        Dictionary<string, string> environment = HomeEnvironment(home);

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        run.AssertExit(2);
        Assert.Equal(["SY-BUILD"], NotificationIds(run));
        Assert.Contains("Read-only file system", NotificationText(run, "SY-BUILD"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(home, ".config", "planted.txt")), "the restore planted a file in the real $HOME.");
    }

    // A $HOME that does not exist cannot be made read-only, so the run fails closed before any build: the trust layer's SDK
    // version cross-check answers first (SY-TRUST), the restore's own $HOME check (SY-SANDBOX) is the second line.
    [Fact]
    public async Task AMissingHome_FailsClosedBeforeAnyBuildAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", NoCompileTargets);
        string missing = Path.Combine(_repo.Wrapper, "no-such-home");
        Dictionary<string, string> environment = HomeEnvironment(missing);

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        run.AssertExit(2);
        string[] ids = NotificationIds(run);
        Assert.True(ids is ["SY-SANDBOX"] or ["SY-TRUST"], "unexpected notifications: " + string.Join(", ", ids));
        Assert.False(File.Exists(Path.Combine(_repo.Root, "Clean", "builds.txt")), "a build ran although the $HOME was missing.");
    }

    // M-3 (#962 review): the run's packages root INSIDE the cold $HOME is covered by the .nuget throwaway, so the
    // throwaway is the run's effective packages root: the restore writes the packages into it, the build loads them from
    // there (the build's sandbox mounts the throwaway read-only at $HOME/.nuget), and the real $HOME stays empty of them.
    // The run's own exit is the observation: with the real, empty root bound instead, the build would find no analyzers.
    [Fact]
    public async Task APackagesRootInsideTheColdHome_IsRestoredIntoTheThrowawayAndTheBuildLoadsItFromThereAsync()
    {
        string home = CleanFixtureWithAColdHome();
        string packages = Path.Combine(home, ".nuget", "packages");
        Dictionary<string, string> environment = HomeEnvironment(home);
        environment["NUGET_PACKAGES"] = packages;

        ToolRun run = await CheckCleanInTheSandboxAsync(environment);

        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-SANDBOX" or "SY-BUILD" or "SY-TRUST");
        Assert.False(Directory.Exists(packages), "the restore put its packages into the real $HOME.");
    }

    // Condition (a) of decision 0009: bwrap is started on a dedicated thread, because --die-with-parent binds to the thread
    // that forked it and a retiring pool thread would SIGKILL the sandbox (the mutate exit 137). Restore and build each
    // outlast the pool's idle time, and the check is started from a pool thread.
    [Fact]
    public async Task RestoreAndBuildLongerThanAPoolThreadsIdleTime_StillCompleteWhenStartedFromAPoolThreadAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", SlowRestoreAndBuildTargets);

        ToolRun run = await Task.Run(async () => await _repo.CheckCopiedAsync("Clean"), TestContext.Current.CancellationToken);

        run.AssertExit(0);
        Assert.Equal(["restore", "build"], await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "slow.txt"), TestContext.Current.CancellationToken));
        Assert.Contains("sandbox: bwrap", run.Stdout, StringComparison.Ordinal);
    }

    // Condition (c): no compiler server or MSBuild node from outside the sandbox is reused. The observable is what the
    // build can see: a compiler server is found through a named pipe under /tmp and is a process of the host, and the sandbox
    // has its own PID namespace and an empty /tmp. A host compiler server (with a pipe name no build would derive) is started
    // before the check; the processes the build lists do not include it, and do include the build's own MSBuild, which proves
    // that the listing works.
    [Fact]
    public async Task HostCompilerServerStartedBeforeTheCheck_IsInvisibleToTheSandboxedBuildAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", ListProcessesTargets);
        string pipe = "sy11a-decoy-" + Guid.NewGuid().ToString("N");
        using Process hostServer = await StartHostCompilerServerAsync(pipe);
        try
        {
            await WaitForCommandLineAsync(hostServer, pipe);

            ToolRun run = await _repo.CheckCopiedAsync("Clean");

            run.AssertExit(0);
            string seen = await File.ReadAllTextAsync(Path.Combine(_repo.Root, "Clean", "procs.txt"), TestContext.Current.CancellationToken);
            // `dotnet build` hosts MSBuild in its own process, so the build's own process is `dotnet build ...`, not MSBuild.dll: the
            // listing shows it twice, once as the sandbox's bwrap command line and once as the build itself.
            Assert.True(seen.Split("dotnet build ").Length > 2, seen);
            Assert.DoesNotContain(pipe, seen, StringComparison.Ordinal);
            Assert.False(hostServer.HasExited, "the host compiler server must be left alone.");
        }
        finally
        {
            hostServer.Kill(entireProcessTree: true);
        }
    }

    // The per-run copy of sy11a-lint.targets (#498) lives under <tempRoot>/tool and is what the child builds import, through the
    // -p:CustomAfterDirectoryBuildTargets switch. The sandbox binds that directory read-only, so the build can neither delete nor
    // overwrite the copy (a 0444 file alone would not stop a delete or a replace in a writable directory). The observable is the
    // build's own view: the probe target records the property, whether the file exists, and the outcome of a Delete and of a Copy
    // onto the copy, both with ContinueOnError so the run itself still completes and the record can be read.
    [Fact]
    public async Task ThePerRunTargetsCopyTheBuildImports_CannotBeDeletedOrReplacedByTheSandboxedBuildAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile(
            "Clean/Directory.Build.targets",
            """
            <Project>
              <Target Name="ProbeTargetsCopy" BeforeTargets="CoreCompile">
                <PropertyGroup>
                  <ProbeCopy>$(CustomAfterDirectoryBuildTargets)</ProbeCopy>
                  <ProbeExistsBefore>$([System.IO.File]::Exists('$(ProbeCopy)'))</ProbeExistsBefore>
                </PropertyGroup>
                <Delete Files="$(ProbeCopy)" ContinueOnError="true" />
                <PropertyGroup><ProbeDelete>$(MSBuildLastTaskResult)</ProbeDelete></PropertyGroup>
                <Copy SourceFiles="$(MSBuildProjectFullPath)" DestinationFiles="$(ProbeCopy)" ContinueOnError="true" />
                <PropertyGroup>
                  <ProbeCopyResult>$(MSBuildLastTaskResult)</ProbeCopyResult>
                  <ProbeExistsAfter>$([System.IO.File]::Exists('$(ProbeCopy)'))</ProbeExistsAfter>
                </PropertyGroup>
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/probe.txt" Overwrite="true"
                                  Lines="copy=$(ProbeCopy);existsBefore=$(ProbeExistsBefore);delete=$(ProbeDelete);replace=$(ProbeCopyResult);existsAfter=$(ProbeExistsAfter)" />
              </Target>
            </Project>
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        string[] probe = await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "probe.txt"), TestContext.Current.CancellationToken);
        Assert.Equal(5, probe.Length);
        string copy = probe[0]["copy=".Length..];
        Assert.Equal("sy11a-lint.targets", Path.GetFileName(copy));
        Assert.Equal("tool", Path.GetFileName(Path.GetDirectoryName(copy)));
        Assert.StartsWith(Path.GetTempPath(), copy, StringComparison.Ordinal);
        Assert.DoesNotContain(AppContext.BaseDirectory, copy, StringComparison.Ordinal);
        Assert.Equal(["existsBefore=True", "delete=false", "replace=false", "existsAfter=True"], probe[1..]);
        run.AssertExit(0);
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.DoesNotContain(Results(run.Sarif), r => (string?)r["ruleId"] is "SY-TRUST");
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-TRUST" or "SY-SANDBOX");
    }

    // Condition (b), the shared-user world: an outer bwrap that keeps the host's user namespace leaves root visible, so
    // #961's ownership check still sees /usr/bin as root's and the gate works inside it exactly as outside one — the world
    // the RealStryker and mutate runs want. The check is mechanical on purpose (#961): it stats what the resolution found
    // and refuses anything not root's, so this row pins that the sharing world passes it unchanged. An unprivileged bwrap
    // needs its own user namespace for the mounts — bwrap's default is to unshare it, and this host's bwrap knows no
    // --share-user — so the row probes its own outer wrapper first and is skipped by design, naming that, where the host
    // cannot start one (decision 0009 condition (b): the check inside them works, or is skipped by design and the test
    // says which); the sibling row pins what every outer bwrap on such a host does instead. The outer wrapper needs
    // --proc /proc: with --unshare-pid the host's /proc does not know the new namespace's pids, and the inner bwrap fails
    // reading /proc/<pid>/ns when it sets its own namespaces up.
    [Fact]
    public async Task CheckInsideAnOuterBwrapWithASharedUserNamespace_WorksExactlyAsOutsideAsync()
    {
        RequireLinuxSandbox();
        string[] sharedUserOuter = ["--share-user", "--dev-bind", "/", "/", "--unshare-pid", "--proc", "/proc", "--die-with-parent", "--"];
        ProcessStartInfo probe = ChildProcess.StartInfo("bwrap", workingDirectory: null, [.. sharedUserOuter, "true"]);
        (int probeExit, _, string probeError) = await ChildProcess.RunToEndAsync(
            probe, "the shared-user outer bwrap probe", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.SkipUnless(
            probeExit is 0,
            "this host cannot start an outer bwrap that shares the user namespace, so decision 0009 (b)'s shared-user world is not reachable here; the unsharing world is pinned by the sibling row. The probe said: "
                + probeError.Trim());

        _repo.CopyFixture("Ca1822", "Ca1822");
        string sarifPath = Path.Combine(_repo.Root, "out", "check.sarif");

        ToolRun run = await RunAsync(
            ["check", "--full", Path.Combine(_repo.Root, "Ca1822"), "--output", sarifPath],
            _repo.Policy.Environment,
            wrapper: ["bwrap", .. sharedUserOuter],
            workingDirectory: _repo.Root);
        run = LoadSarif(run, sarifPath);

        run.AssertExit(1);
        Assert.Contains("sandbox: bwrap", run.Stdout, StringComparison.Ordinal);
        Assert.Contains(Results(run.Sarif), r => (string?)r["ruleId"] is "CA1822");
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-SANDBOX");
    }

    // Condition (b), the unshared world: the outer bwrap runs with its own user namespace (stated here, because bwrap's
    // default supplies it silently). The namespace maps root away — only the invoking user is mapped, so root-owned
    // /usr/bin, the directory of the bwrap the resolution found, reads as the overflow uid 65534 inside it — and #961's
    // mechanical ownership check refuses that bwrap BEFORE anything starts: a gate that cannot see root cannot prove root
    // owns its sandbox program, and it fails closed on purpose rather than trust what the namespace shows it. The refusal
    // is the sandbox-problem shape: exit 2, SY-SANDBOX alone naming the bwrap path's directory and the violated uid
    // condition, `sandbox: unavailable`, nothing retried, and no build ran.
    [Fact]
    public async Task CheckInsideAnOuterBwrapWithAnUnsharedUserNamespace_IsRefusedAndNoBuildRunsAsync()
    {
        RequireLinuxSandbox();
        _repo.CopyFixture("Ca1822", "Ca1822");
        _repo.WriteFile("Ca1822/Directory.Build.targets", NoCompileTargets);
        string sarifPath = Path.Combine(_repo.Root, "out", "check.sarif");

        ToolRun run = await RunAsync(
            ["check", "--full", Path.Combine(_repo.Root, "Ca1822"), "--output", sarifPath],
            _repo.Policy.Environment,
            wrapper: ["bwrap", "--unshare-user", "--dev-bind", "/", "/", "--unshare-pid", "--proc", "/proc", "--die-with-parent", "--"],
            workingDirectory: _repo.Root);
        run = LoadSarif(run, sarifPath);

        run.AssertExit(2);
        Assert.Equal(["SY-SANDBOX"], NotificationIds(run));
        Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
        string refusal = NotificationText(run, "SY-SANDBOX");
        Assert.Contains("/usr/bin", refusal, StringComparison.Ordinal);
        Assert.Contains("is owned by uid 65534, not root (uid 0)", refusal, StringComparison.Ordinal);
        Assert.Contains("sandbox: unavailable", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("retrying", run.Stderr, StringComparison.Ordinal);
        Assert.False(
            File.Exists(Path.Combine(_repo.Root, "Ca1822", "builds.txt")),
            "a build ran although the sandbox was refused." + Environment.NewLine + run.Describe());
    }

    // The no-git layout of these end-to-end repositories: the repository root falls back to the target directory, so the
    // Directory.Build.props that gives the project the policy sits ABOVE every root the sandbox binds. It is two levels above
    // the target (wrapper/Directory.Build.props, wrapper/repo/Clean), under /tmp, which the sandbox covers with a closed
    // tmpfs; the walked-up build files are bound back, so the sandboxed build still gets the policy.
    [Fact]
    public async Task DirectoryBuildPropsTwoLevelsAboveTheTargetUnderTmp_StillGivesTheSandboxedBuildThePolicyAsync()
    {
        RequireLinuxSandbox();
        RequireWrapperUnderTmp();
        _repo.CopyFixture("Clean", "Clean");
        File.Move(Path.Combine(_repo.Root, "Directory.Build.props"), Path.Combine(_repo.Wrapper, "Directory.Build.props"));
        Assert.False(Directory.Exists(Path.Combine(_repo.Root, ".git")) || Directory.Exists(Path.Combine(_repo.Wrapper, ".git")), "the layout must have no git.");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(0);
        Assert.Contains("sandbox: bwrap", run.Stdout.Split('\n', StringSplitOptions.TrimEntries), StringComparer.Ordinal);
        Assert.DoesNotContain(Results(run.Sarif), r => (string?)r["ruleId"] is "SY-NOPOLICY");
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-SANDBOX");
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
    }

    // A NuGet.config above the repository and the local feed it names both live under /tmp, outside every bound root. The
    // sandboxed restore reads them: the run starts with an empty packages folder, so Sy11a.Analyzers can only come from the
    // feed, and the restore puts it into the folder.
    [Fact]
    public async Task LocalFeedAndNuGetConfigUnderTmpOutsideTheRepository_AreSeenByTheSandboxedRestoreAsync()
    {
        RequireLinuxSandbox();
        RequireWrapperUnderTmp();
        string configPath = Path.Combine(_repo.Wrapper, "NuGet.config");
        Assert.True(File.Exists(configPath), "the NuGet.config must sit above the repository.");

        // The shared policy feed lives under TMPDIR; this test's feed is its own copy of the package, under /tmp beside the repository.
        string feed = Directory.CreateDirectory(Path.Combine(_repo.Wrapper, "feed")).FullName;
        foreach (string package in Directory.GetFiles(_repo.Policy.FeedDirectory, "Sy11a.Analyzers.*.nupkg"))
        {
            File.Copy(package, Path.Combine(feed, Path.GetFileName(package)));
        }

        await File.WriteAllTextAsync(
            configPath,
            (await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken)).Replace(_repo.Policy.FeedDirectory, feed, StringComparison.Ordinal),
            TestContext.Current.CancellationToken);
        Assert.StartsWith("/tmp/", feed, StringComparison.Ordinal);
        _repo.CopyFixture("Clean", "Clean");
        string freshPackages = Directory.CreateDirectory(Path.Combine(_repo.Wrapper, "fresh-packages")).FullName;
        Dictionary<string, string> environment = new(_repo.Policy.Environment, StringComparer.Ordinal) { ["NUGET_PACKAGES"] = freshPackages };

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        run.AssertExit(0);
        Assert.Contains("sandbox: bwrap", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-BUILD" or "SY-SANDBOX");
        Assert.True(
            Directory.Exists(Path.Combine(freshPackages, "sy11a.analyzers", _repo.Policy.PackageVersion)),
            "the sandboxed restore did not bring Sy11a.Analyzers from the local feed." + Environment.NewLine + run.Describe());
    }

    // A repository's NuGet.config can name any directory as a local feed. One that holds a listening Unix socket would bring
    // the host process behind it into the closed tmpfs, so the check refuses to start (SY-SANDBOX, exit 2) and no build runs.
    [Fact]
    public async Task NuGetConfigNamingATmpFeedWithAListeningUnixSocket_IsASandboxProblemAndNoBuildRunsAsync()
    {
        RequireLinuxSandbox();
        RequireWrapperUnderTmp();
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", NoCompileTargets);
        string socketDirectory = Directory.CreateDirectory(Path.Combine("/tmp", "sy11a-sockfeed-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(Path.Combine(socketDirectory, "host.sock")));
            listener.Listen(1);
            string configPath = Path.Combine(_repo.Wrapper, "NuGet.config");
            string config = await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(
                configPath,
                config.Replace("<clear />", $"<clear />\n    <add key=\"sockets\" value=\"{socketDirectory}\" />", StringComparison.Ordinal),
                TestContext.Current.CancellationToken);

            ToolRun run = await _repo.CheckCopiedAsync("Clean");

            run.AssertExit(2);
            Assert.Equal(["SY-SANDBOX"], NotificationIds(run));
            Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
            Assert.Contains("Unix socket", NotificationText(run, "SY-SANDBOX"), StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(_repo.Root, "Clean", "builds.txt")), "a build ran although the sandbox was refused." + Environment.NewLine + run.Describe());
            Assert.DoesNotContain("retrying", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(socketDirectory, recursive: true);
        }
    }

    // The project imports a props file under /tmp, outside every bound root, guarded by Exists(). On the host the import happens
    // (the property is set); in the sandbox the closed tmpfs hides the file, so MSBuild skips the import without any diagnostic.
    // A target writes the property into probe.txt, so what the sandboxed build saw is observable.
    private string PrepareSharedImportProject(bool fileOnHost, char fileSeparator = '/')
    {
        string props = Path.Combine(_sharedDirectory, "policy.props");
        string written = _sharedDirectory + fileSeparator + "policy.props";
        _repo.CopyFixture("Clean", "Clean");
        _repo.InsertIntoProject("Clean/Clean.csproj", $"<Import Project=\"{written}\" Condition=\"Exists('{written}')\" />");
        _repo.WriteFile("Clean/Directory.Build.targets", """
            <Project>
              <Target Name="ProbeSharedPolicy" BeforeTargets="CoreCompile">
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/probe.txt" Overwrite="true" Lines="shared=$(Sy11aSharedPolicy)" />
              </Target>
            </Project>
            """);
        if (fileOnHost)
        {
            _ = Directory.CreateDirectory(_sharedDirectory);
            File.WriteAllText(props, "<Project><PropertyGroup><Sy11aSharedPolicy>yes</Sy11aSharedPolicy></PropertyGroup></Project>");
        }

        return props;
    }

    [Fact]
    public async Task ExistsGuardedImportOfAHostFileUnderTmpOutsideEveryBoundRoot_IsASandboxProblemAsync()
    {
        RequireLinuxSandbox();
        RequireWrapperUnderTmp();
        string props = PrepareSharedImportProject(fileOnHost: true);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        Assert.Equal(["SY-SANDBOX"], NotificationIds(run));
        string text = NotificationText(run, "SY-SANDBOX");
        Assert.Contains(props, text, StringComparison.Ordinal);
        Assert.Contains("(FalseCondition)", text, StringComparison.Ordinal);
        Assert.Contains("move it under a bound root", text, StringComparison.Ordinal);
        Assert.Equal("shared=", (await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "probe.txt"), TestContext.Current.CancellationToken))[0]);
        Assert.DoesNotContain("retrying", run.Stderr, StringComparison.Ordinal);
    }

    // #482: MSBuild probes `Exists()` with `\` read as `/` on Unix, yet the logged condition keeps the backslash.
    [Fact]
    public async Task ExistsGuardedImportOfAHostFileWrittenWithABackslash_IsASandboxProblemAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Backslash normalisation is MSBuild's Unix behaviour.");
        RequireLinuxSandbox();
        RequireWrapperUnderTmp();
        string props = PrepareSharedImportProject(fileOnHost: true, fileSeparator: '\\');

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        Assert.Equal(["SY-SANDBOX"], NotificationIds(run));
        string text = NotificationText(run, "SY-SANDBOX");
        Assert.Contains(props, text, StringComparison.Ordinal);
        Assert.Contains("(FalseCondition)", text, StringComparison.Ordinal);
        Assert.Equal("shared=", (await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "probe.txt"), TestContext.Current.CancellationToken))[0]);
    }

    [Fact]
    public async Task ExistsGuardedImportOfAFileThatIsAbsentOnTheHost_IsCleanAsync()
    {
        RequireLinuxSandbox();
        RequireWrapperUnderTmp();
        _ = PrepareSharedImportProject(fileOnHost: false);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(0);
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-SANDBOX" or "SY-BUILDLOG");
        Assert.Equal("shared=", (await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "probe.txt"), TestContext.Current.CancellationToken))[0]);
    }

    private static string WritableTmpOrTempPath()
    {
        try
        {
            string probe = Path.Combine("/tmp", "sy11a-probe-" + Guid.NewGuid().ToString("N"));
            _ = Directory.CreateDirectory(probe);
            Directory.Delete(probe);
            return "/tmp";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Path.GetTempPath();
        }
    }

    // These pins are about the hidden /tmp: the layout must really be under it.
    private void RequireWrapperUnderTmp() =>
        Assert.SkipUnless(_repo.Wrapper.StartsWith("/tmp/", StringComparison.Ordinal), "/tmp is missing or not writable, and the sandbox hides it.");

    private static string OnPath(string name)
    {
        string? found = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(path => File.Exists(path));
        return found ?? throw new InvalidOperationException($"{name} is not on the PATH.");
    }

    private static async Task<Process> StartHostCompilerServerAsync(string pipe)
    {
        ProcessStartInfo startInfo = new("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        startInfo.ArgumentList.Add(Path.Combine(await SdkRoslynDirectoryAsync(), "bincore", "VBCSCompiler.dll"));
        startInfo.ArgumentList.Add("-pipename:" + pipe);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("The compiler server did not start.");
    }

    private static async Task WaitForCommandLineAsync(Process process, string text)
    {
        string path = string.Create(CultureInfo.InvariantCulture, $"/proc/{process.Id}/cmdline");
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (File.Exists(path) && (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Contains(text, StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException("The host compiler server did not show its command line.");
    }
}
