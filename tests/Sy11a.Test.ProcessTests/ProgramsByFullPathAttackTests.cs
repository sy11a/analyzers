using System.Diagnostics;
using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// The test tool starts bwrap and docker by resolved full path, never by name (#951): a bwrap, docker or true committed in the
// checkout and reached through an in-checkout, empty or relative PATH entry is not started, not as the preflight probe, not
// as the small-tier test sandbox and not as the Stryker sandbox. Each row plants a hostile script that leaves a marker, puts
// its directory first on the process PATH and calls the production entry point; the control starts the bare name and shows
// the fixture is hostile. With no trusted program the answer is "not available" or the step's could-not-start result.
// The PATH and the current directory are process wide and are put back.
[Collection(EnvironmentCollection.Name)]
[SupportedOSPlatform("linux")]
public sealed class ProgramsByFullPathAttackTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private readonly List<string> _plants = [];

    private readonly string? _hostPath = Environment.GetEnvironmentVariable("PATH");

    private readonly string _currentDirectory = Directory.GetCurrentDirectory();

    public static TheoryData<string> Entries => ["checkout-bin", "empty", "relative"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Checkout => _temp.Combine("checkout");

    private string Marker => _temp.Combine("hostile-ran");

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_currentDirectory);
        Environment.SetEnvironmentVariable("PATH", _hostPath);
        foreach (string plant in _plants)
        {
            try
            {
                Directory.Delete(plant, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        _temp.Dispose();
    }

    private static async Task PlantHostileAsync(string directory, string name, string marker)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        await File.WriteAllTextAsync(path, "#!/bin/sh\n: > '" + marker + "'\nexit 0\n", Token);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // The checkout, the hostile program where the entry leads, the current directory the entry needs, and the PATH: the entry
    // first, then the host's own PATH unless the row asks for the entry alone.
    private async Task ArrangeAsync(string program, string entryKind, bool withHostPath)
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        bool inBin = !string.Equals(entryKind, "empty", StringComparison.Ordinal);
        await PlantHostileAsync(inBin ? Path.Combine(Checkout, "bin") : Checkout, program, Marker);
        string entry = entryKind switch
        {
            "checkout-bin" => Path.Combine(Checkout, "bin"),
            "empty" => string.Empty,
            _ => "bin",
        };
        Directory.SetCurrentDirectory(string.Equals(entryKind, "checkout-bin", StringComparison.Ordinal) ? _temp.Path : Checkout);
        Environment.SetEnvironmentVariable("PATH", withHostPath ? entry + Path.PathSeparator + _hostPath : entry);
    }

    private void SetHostPath()
    {
        Environment.SetEnvironmentVariable("PATH", _hostPath);
        Directory.SetCurrentDirectory(_temp.Path);
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
    }

    private static async Task StartBareAsync(string name, string workingDirectory)
    {
        ProcessStartInfo startInfo = new(name)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("the bare name did not start");
        await process.WaitForExitAsync(Token);
    }

    [Theory]
    [InlineData("bwrap", "checkout-bin")]
    [InlineData("bwrap", "empty")]
    [InlineData("bwrap", "relative")]
    [InlineData("docker", "checkout-bin")]
    [InlineData("docker", "empty")]
    [InlineData("docker", "relative")]
    [InlineData("true", "checkout-bin")]
    [InlineData("true", "empty")]
    [InlineData("true", "relative")]
    public async Task Control_TheBareNameStartsTheHostileProgramAsync(string program, string entryKind)
    {
        await ArrangeAsync(program, entryKind, withHostPath: true);

        await StartBareAsync(program, Checkout);

        Assert.True(File.Exists(Marker), "the fixture is not hostile: the bare name did not find the planted " + program);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task PreflightBubblewrap_StartsNoHostileBwrap_AndAnswersLikeTheCleanPathAsync(string entryKind)
    {
        SetHostPath();
        string? baseline = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);
        await ArrangeAsync("bwrap", entryKind, withHostPath: true);

        string? problem = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);

        Assert.False(File.Exists(Marker), "the preflight ran the bwrap of the checkout");
        Assert.Equal(baseline, problem);
    }

    // With no trusted PATH entry holding bwrap the preflight answers its not-available message (#951's shape): a
    // problem string, never a start of anything.
    [Theory]
    [MemberData(nameof(Entries))]
    public async Task PreflightBubblewrap_WithNoTrustedBwrap_IsNotAvailableAsync(string entryKind)
    {
        await ArrangeAsync("bwrap", entryKind, withHostPath: false);

        string? problem = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);

        Assert.NotNull(problem);
        Assert.False(File.Exists(Marker), "the preflight ran the bwrap of the checkout");
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task PreflightBubblewrap_InnerTrue_IsNeverTheOneOfTheCheckoutAsync(string entryKind)
    {
        SetHostPath();
        string? baseline = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);
        await ArrangeAsync("true", entryKind, withHostPath: true);

        string? problem = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);

        Assert.False(File.Exists(Marker), "the probe's sandbox ran the true of the checkout");
        Assert.Equal(baseline, problem);
    }

    // The preflight probe's inner `true` (#951): the fixed candidates /usr/bin/true then /bin/true — never a PATH lookup —
    // so a hostile `true` planted in a TRUSTED PATH directory, ahead of the host's own entries, is not started either: it
    // would leave the marker inside the probe's sandbox.
    [Theory]
    [MemberData(nameof(Entries))]
    public async Task PreflightBubblewrap_InnerTrue_IsTheFixedCandidate_NeverOneFromThePathAsync(string entryKind)
    {
        SetHostPath();
        string? baseline = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);
        await ArrangeAsync("true", entryKind, withHostPath: true);
        string trusted = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sy11a-true-atk-" + Guid.NewGuid().ToString("N"))).FullName;
        await PlantHostileAsync(trusted, "true", Marker);
        Environment.SetEnvironmentVariable("PATH", trusted + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty));
        try
        {
            string? problem = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);

            Assert.False(File.Exists(Marker), "the probe's sandbox ran a true from the PATH");
            Assert.Equal(baseline, problem);
        }
        finally
        {
            Directory.Delete(trusted, recursive: true);
        }
    }

    // #961: the ownership check's refusal IS the preflight's problem text — the plant's path and the violated ownership
    // condition — never the not-available message and never a start of the plant. The callers report it under their own
    // SYT-PREFLIGHT id with exit 2.
    [Fact]
    public async Task PreflightBubblewrap_WithAUserOwnedBwrapOnATrustedPathEntry_AnswersTheRefusalTextAsync()
    {
        string bin = await PlantBwrapOnATrustedEntryAsync(HostileBwrapScript);

        string? problem = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);

        Assert.NotNull(problem);
        Assert.Contains(bin, problem, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", problem, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), "the preflight ran the planted bwrap");
    }

    // The same refusal through the shared preflight of the two commands: a small-tier selection asks for the sandbox, and
    // the refusal is what comes back — the text the callers report under SYT-PREFLIGHT with exit 2.
    [Fact]
    public async Task TheSandboxAndDockerPreflight_WithAUserOwnedBwrapOnATrustedPathEntry_AnswersTheRefusalTextAsync()
    {
        string bin = await PlantBwrapOnATrustedEntryAsync(HostileBwrapScript);

        string? problem = await CommonSteps.CheckSandboxAndDockerPreflightAsync(SmallSelection(), Checkout, Token);

        Assert.NotNull(problem);
        Assert.Contains(bin, problem, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", problem, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), "the preflight ran the planted bwrap");
    }

    // The clean host: the resolution passes — the host's own root-owned bwrap — and the probe starts it as a sandbox, so
    // the preflight has no problem to report.
    [Fact]
    public async Task PreflightBubblewrap_OnTheCleanHostPath_IsAvailableAsync()
    {
        SetHostPath();

        string? problem = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);

        Assert.Null(problem);
    }

    // The not-available answer with a resolution that PASSES: the only shape that reaches it is a bwrap the ownership
    // check accepts and the probe cannot start as a sandbox. The seam is the way in — the owner of a path a test user
    // cannot fake — and it is put back to null right after the call.
    [Fact]
    public async Task PreflightBubblewrap_WithARootOwnedBwrapThatIsNoSandbox_IsNotAvailableAsync()
    {
        _ = await PlantBwrapOnATrustedEntryAsync("#!/bin/sh\nexit 1\n");
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        try
        {
            string? problem = await PreflightChecks.BubblewrapProblemAsync(Checkout, Token);

            Assert.Equal(PreflightChecks.BubblewrapNotAvailableMessage, problem);
        }
        finally
        {
            OwnershipReadSeam.Reset();
        }
    }

    // A selection with one small-tier project: the small tier is the one the sandbox preflight covers.
    private List<TestProject> SmallSelection()
    {
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        return [new TestProject("Foo.Tests", Path.Combine(Checkout, "Foo.Tests.csproj"), "Foo.Tests", Path.Combine(Checkout, "bin"), limit)];
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task PreflightDocker_StartsNoHostileDocker_AndAnswersLikeTheCleanPathAsync(string entryKind)
    {
        SetHostPath();
        bool baseline = await PreflightChecks.DockerProblemAsync(Checkout, Token) is null;
        await ArrangeAsync("docker", entryKind, withHostPath: true);

        bool reachable = await PreflightChecks.DockerProblemAsync(Checkout, Token) is null;

        Assert.False(File.Exists(Marker), "the preflight ran the docker of the checkout");
        Assert.Equal(baseline, reachable);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task PreflightDocker_WithNoTrustedDocker_IsNotReachableAsync(string entryKind)
    {
        await ArrangeAsync("docker", entryKind, withHostPath: false);

        Assert.NotNull(await PreflightChecks.DockerProblemAsync(Checkout, Token));
        Assert.False(File.Exists(Marker), "the preflight ran the docker of the checkout");
    }

    // #979: a docker planted in a user-owned directory the PATH trusts (#951's sense) is refused by the ownership check,
    // like the bwrap plant of #961: a fake docker would answer `docker info` itself and then run the medium and large
    // tiers' container commands unsandboxed. The preflight's problem is the refusal text - the plant's directory, the
    // violated condition and the program's own noun, never the sandbox's - and the plant is never started.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task PreflightDocker_WithAUserOwnedDockerOnATrustedPathEntry_AnswersTheRefusalTextAsync()
    {
        string bin = await PlantBwrapOnATrustedEntryAsync("#!/bin/sh\n: > '" + Marker + "'\nexit 0\n", "docker");

        string? problem = await PreflightChecks.DockerProblemAsync(Checkout, Token);

        Assert.NotNull(problem);
        Assert.Contains(bin, problem, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", problem, StringComparison.Ordinal);
        Assert.Contains("docker executable", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("sandbox program", problem, StringComparison.Ordinal);
        Assert.NotEqual(PreflightChecks.DockerNotReachableMessage, problem, StringComparer.Ordinal);
        Assert.False(File.Exists(Marker), "the preflight ran the planted docker");
    }

    // The same refusal through the shared preflight of the two commands: a medium-tier selection asks for docker.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task TheSandboxAndDockerPreflight_WithAUserOwnedDockerOnATrustedPathEntry_AnswersTheRefusalTextAsync()
    {
        string bin = await PlantBwrapOnATrustedEntryAsync("#!/bin/sh\n: > '" + Marker + "'\nexit 0\n", "docker");
        Assert.True(TierLimits.TryGet("medium", out TestTierLimit limit));
        List<TestProject> selection = [new TestProject("Foo.Tests", Path.Combine(Checkout, "Foo.Tests.csproj"), "Foo.Tests", Path.Combine(Checkout, "bin"), limit)];

        string? problem = await CommonSteps.CheckSandboxAndDockerPreflightAsync(selection, Checkout, Token);

        Assert.NotNull(problem);
        Assert.Contains(bin, problem, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", problem, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), "the preflight ran the planted docker");
    }

    // The control of the two rows above: the same stub, answered as root-owned and unwritable through the seam, passes
    // the check and IS started - so the refusal comes from the ownership check and from nothing else about the fixture.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task PreflightDocker_WithTheSamePlantAnsweredAsRootOwned_StartsItAndHasNoProblemAsync()
    {
        _ = await PlantBwrapOnATrustedEntryAsync("#!/bin/sh\n: > '" + Marker + "'\nexit 0\n", "docker");
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        try
        {
            string? problem = await PreflightChecks.DockerProblemAsync(Checkout, Token);

            Assert.Null(problem);
            Assert.True(File.Exists(Marker), "the root-owned docker was not started");
        }
        finally
        {
            OwnershipReadSeam.Reset();
        }
    }

    // #1042: `docker info` starts every CLI plugin binary of <config>/cli-plugins, by default the user-writable
    // ~/.docker/cli-plugins. The stub docker follows that contract: it runs each file of the cli-plugins directory of
    // $DOCKER_CONFIG, else of the plant home's .docker, and answers like a reachable daemon. With the probe's config
    // naming a directory of the gate's own, the plant of the home is never executed; without it, it is.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task PreflightDocker_DoesNotRunAPluginPlantedInTheUsersCliPluginsAsync()
    {
        string plugins = Directory.CreateDirectory(Path.Combine(_temp.Combine("home"), ".docker", "cli-plugins")).FullName;
        string plugin = Path.Combine(plugins, "docker-evil");
        await File.WriteAllTextAsync(plugin, "#!/bin/sh\n: > '" + Marker + "'\n", Token);
        File.SetUnixFileMode(plugin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string script = "#!/bin/sh\nfor p in \"${DOCKER_CONFIG:-" + _temp.Combine("home") + "/.docker}\"/cli-plugins/*; do\n"
            + "  [ -f \"$p\" ] && \"$p\"\ndone\nexit 0\n";
        _ = await PlantBwrapOnATrustedEntryAsync(script, "docker");
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        try
        {
            string? problem = await PreflightChecks.DockerProblemAsync(Checkout, Token);

            Assert.Null(problem);
            Assert.False(File.Exists(Marker), "docker info ran a plugin of the user's cli-plugins directory");
        }
        finally
        {
            OwnershipReadSeam.Reset();
        }
    }

    // #1042: the config directory the probe hands docker is a fresh, empty directory of the gate's own - not the home's
    // .docker - and it is removed when the probe ends. The stub records what it saw: the value, and whether the
    // directory held anything.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task PreflightDocker_RunsDockerInfoWithAnEmptyConfigDirectoryThatIsRemovedAfterwardsAsync()
    {
        string seen = _temp.Combine("config-seen");
        string script = "#!/bin/sh\nprintf '%s' \"$DOCKER_CONFIG\" > '" + seen + "'\n"
            + "[ -z \"$(ls -A \"$DOCKER_CONFIG\")\" ] && : > '" + seen + "-empty'\nexit 0\n";
        _ = await PlantBwrapOnATrustedEntryAsync(script, "docker");
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        try
        {
            string? problem = await PreflightChecks.DockerProblemAsync(Checkout, Token);

            Assert.Null(problem);
        }
        finally
        {
            OwnershipReadSeam.Reset();
        }

        string config = await File.ReadAllTextAsync(seen, Token);
        Assert.True(Path.IsPathFullyQualified(config), "DOCKER_CONFIG was not set to a full path: " + config);
        Assert.StartsWith(Path.GetTempPath(), config, StringComparison.Ordinal);
        Assert.True(File.Exists(seen + "-empty"), "the config directory was not empty");
        Assert.False(Directory.Exists(config), "the config directory outlived the probe");
    }

    // A docker with a write bit for group or others in a root-owned chain is refused by the mode, not the uid.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task PreflightDocker_WithAGroupWritableDocker_IsRefusedByItsWriteBitAsync()
    {
        string bin = await PlantBwrapOnATrustedEntryAsync("#!/bin/sh\n: > '" + Marker + "'\nexit 0\n", "docker");
        string docker = Path.Combine(bin, "docker");
        OwnershipReadSeam.Set(path => (Uid: 0u, Mode: string.Equals(path, docker, StringComparison.Ordinal) ? 0b0_010_000u : 0u));
        try
        {
            string? problem = await PreflightChecks.DockerProblemAsync(Checkout, Token);

            Assert.NotNull(problem);
            Assert.Contains(docker, problem, StringComparison.Ordinal);
            Assert.Contains("docker executable is writable by group or others", problem, StringComparison.Ordinal);
            Assert.False(File.Exists(Marker), "the preflight ran the writable docker");
        }
        finally
        {
            OwnershipReadSeam.Reset();
        }
    }

    // #972, docker info's filtered PATH (PreflightChecks.DockerProblemAsync): the docker is a stub in a trusted directory
    // that writes ITS OWN $PATH to a file. The process PATH holds the three hostile entries (in the checkout, empty,
    // relative) before the trusted one. The child must have seen GitEnvironment's filtered PATH - none of the three, every
    // entry fully qualified and outside the checkout - not the inherited one. Without the ApplyPath call the child inherits
    // the process PATH and the written value holds all three.
    [Fact]
    public async Task PreflightDocker_RunsDockerInfoWithTheFilteredPath_NotTheInheritedOneAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        string trusted = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sy11a-972-docker-" + Guid.NewGuid().ToString("N"))).FullName;
        _plants.Add(trusted);
        string written = Path.Combine(trusted, "path-seen-by-docker");
        string docker = Path.Combine(trusted, "docker");
        await File.WriteAllTextAsync(docker, "#!/bin/sh\nprintf '%s' \"$PATH\" > '" + written + "'\nexit 0\n", Token);
        File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string hostile = Path.Combine(Checkout, "bin");
        Directory.SetCurrentDirectory(_temp.Path);
        string inherited = string.Join(Path.PathSeparator, hostile, string.Empty, "bin", trusted, _hostPath);
        Environment.SetEnvironmentVariable("PATH", inherited);

        // The stub sits in a user-owned directory, which the ownership check (#979) refuses; the seam
        // answers it as root-owned so this row keeps pinning the child's PATH and nothing else.
        bool reachable;
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        try
        {
            reachable = await PreflightChecks.DockerProblemAsync(Checkout, Token) is null;
        }
        finally
        {
            OwnershipReadSeam.Reset();
        }

        Assert.True(reachable, "the stub docker was not started");
        string seen = await File.ReadAllTextAsync(written, Token);
        string[] entries = seen.Split(Path.PathSeparator);
        Assert.NotEqual(inherited, seen, StringComparer.Ordinal);
        Assert.DoesNotContain(hostile, entries, StringComparer.Ordinal);
        Assert.DoesNotContain(string.Empty, entries, StringComparer.Ordinal);
        Assert.DoesNotContain("bin", entries, StringComparer.Ordinal);
        Assert.All(entries, entry => Assert.True(Path.IsPathFullyQualified(entry), "a relative entry reached the child: " + entry));
        Assert.All(entries, entry => Assert.False(entry.StartsWith(Checkout, StringComparison.Ordinal), "an entry under the checkout reached the child: " + entry));
    }

    private TestRunRequest SmallRequest()
    {
        Assert.True(TierLimits.TryGet("small", out TestTierLimit limit));
        string target = Path.Combine(Checkout, "t", "Foo.Tests.dll");
        return new TestRunRequest("/usr/share/dotnet/dotnet", target, Path.Combine(Checkout, "results"), Checkout, "Foo.Tests", limit, "Foo.Tests.trx", []);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task SmallTierPlan_NamesNoHostileBwrap_AndNoneAtAllWhenNoTrustedOneExistsAsync(string entryKind)
    {
        SetHostPath();
        string? baseline = TestProcessRunner.Plan(SmallRequest()).FileName;
        await ArrangeAsync("bwrap", entryKind, withHostPath: true);

        string? withHost = TestProcessRunner.Plan(SmallRequest()).FileName;
        await ArrangeAsync("bwrap", entryKind, withHostPath: false);
        string? withoutHost = TestProcessRunner.Plan(SmallRequest()).FileName;

        Assert.False(File.Exists(Marker), "the plan named the bwrap of the checkout");
        Assert.Equal(baseline, withHost, StringComparer.Ordinal);
        Assert.Null(withoutHost);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task SmallTierRun_WithNoTrustedBwrap_CouldNotStart_AndRunsNoHostileOneAsync(string entryKind)
    {
        await ArrangeAsync("bwrap", entryKind, withHostPath: false);

        TestRunResult result = await TestProcessRunner.RunAsync(SmallRequest(), Token);

        Assert.False(File.Exists(Marker), "the test run started the bwrap of the checkout");
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("bubblewrap was not found on a trusted PATH entry outside the repository", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task SmallTierStrykerRun_WithNoTrustedBwrap_CouldNotStart_AndRunsNoHostileOneAsync(string entryKind)
    {
        await ArrangeAsync("bwrap", entryKind, withHostPath: false);
        StrykerRunRequest request = new("/bin/true", _temp.Path, [], _temp.Path, Checkout, Checkout, "small", NuGetPackagesDirectory: null);

        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: null, Token);

        Assert.False(File.Exists(Marker), "the Stryker run started the bwrap of the checkout");
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("bubblewrap was not found on a trusted PATH entry outside the repository", result.Output, StringComparison.Ordinal);
    }

    // A trusted bwrap BEHIND a hostile entry: the hostile entry is first on the PATH and the host's own PATH follows, so a
    // by-name lookup would take the plant. The resolution skips the untrusted entry and the Stryker run answers exactly as it
    // does on the clean host PATH (whatever that is on this machine), with no marker.
    [Theory]
    [MemberData(nameof(Entries))]
    public async Task SmallTierStrykerRun_WithATrustedBwrapBehindAHostileEntry_StartsNoHostileOne_AndAnswersLikeTheCleanPathAsync(string entryKind)
    {
        StrykerRunRequest request = new("/bin/true", _temp.Path, [], _temp.Path, Checkout, Checkout, "small", NuGetPackagesDirectory: null);
        SetHostPath();
        Assert.SkipUnless(
            await PreflightChecks.BubblewrapProblemAsync(Checkout, Token) is null,
            "this host holds no trusted, usable bwrap: without one the hostile entry is not in front of anything and the row proves nothing");
        StrykerRunResult baseline = await StrykerRunner.RunAsync(request, hardTimeout: null, Token);
        await ArrangeAsync("bwrap", entryKind, withHostPath: true);

        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: null, Token);

        Assert.False(File.Exists(Marker), "the Stryker run started the bwrap of the checkout");
        Assert.Equal(baseline.ExitCode, result.ExitCode);
        Assert.Equal(baseline.Output, result.Output);
    }

    // #961, at the plan level: the same plant refuses the resolution before anything starts, and the plan carries the
    // refusal — no start file, the message naming the plant's own directory and the violated ownership condition. The
    // run-level answers of this plant are the two rows below.
    [Fact]
    public async Task SmallTierPlan_WithAUserOwnedBwrapOnATrustedPathEntry_CarriesTheRefusalAsync()
    {
        string bin = await PlantBwrapOnATrustedEntryAsync(HostileBwrapScript);

        TestStartPlan plan = TestProcessRunner.Plan(SmallRequest());

        Assert.False(File.Exists(Marker), "planning started the planted bwrap");
        Assert.Null(plan.FileName);
        Assert.NotNull(plan.Refused);
        Assert.Contains(bin, plan.Refused, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", plan.Refused, StringComparison.Ordinal);
    }

    // #961: a bwrap planted in a user-owned directory the PATH trusts (#951's sense) is refused by the ownership check,
    // and the consumer answers could-not-start with the refusal text — the path of the plant, the violated ownership
    // condition — never a start of the plant and never a fall back to a later PATH entry.
    [Fact]
    public async Task SmallTierRun_WithAUserOwnedBwrapOnATrustedPathEntry_CouldNotStartWithTheRefusalTextAsync()
    {
        string bin = await PlantBwrapOnATrustedEntryAsync(HostileBwrapScript);

        TestRunResult result = await TestProcessRunner.RunAsync(SmallRequest(), Token);

        Assert.False(File.Exists(Marker), "the test run started the planted bwrap");
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains(bin, result.Output, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", result.Output, StringComparison.Ordinal);
    }

    // The same refusal through the Stryker runner's own start program resolution (#961): the small tier's bwrap is the
    // one program the preflight probed, and a refused one is the step's could-not-start answer with the refusal text.
    [Fact]
    public async Task SmallTierStrykerRun_WithAUserOwnedBwrapOnATrustedPathEntry_CouldNotStartWithTheRefusalTextAsync()
    {
        _ = await PlantBwrapOnATrustedEntryAsync(HostileBwrapScript);
        StrykerRunRequest request = new("/bin/true", _temp.Path, [], _temp.Path, Checkout, Checkout, "small", NuGetPackagesDirectory: null);

        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: null, Token);

        Assert.False(File.Exists(Marker), "the Stryker run started the planted bwrap");
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("not root (uid 0)", result.Output, StringComparison.Ordinal);
    }

    // The #961 plant: an executable hostile bwrap in a user-owned absolute directory outside the checkout and the
    // current directory, put first on the PATH ahead of the host's own entries — trusted per #951, refused per #961.
    // The directory is removed on dispose; the PATH and the current directory are put back there too.
    private string HostileBwrapScript => "#!/bin/sh\n: > '" + Marker + "'\nexit 0\n";

    // The same plant with a script of its own: the hostile bwrap leaves the marker and exits 0, while the fake that is
    // no sandbox at all exits nonzero — the probe's answer is the exit code of what it started.
    private async Task<string> PlantBwrapOnATrustedEntryAsync(string script, string program = "bwrap")
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        string bin = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sy11a-961-atk-" + Guid.NewGuid().ToString("N"))).FullName;
        _plants.Add(bin);
        string path = Path.Combine(bin, program);
        await File.WriteAllTextAsync(path, script, Token);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.SetCurrentDirectory(_temp.Path);
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + _hostPath);
        return bin;
    }
}
