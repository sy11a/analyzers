using Sy11a.Gate.GitProcess;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class TestProcessRunnerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string Dotnet = "/usr/share/dotnet/dotnet";
    private const string Repository = "/work/repo";
    private const string Results = "/work/repo/results/Foo.Tests";
    private const string Target = "/work/repo/src/Foo.Tests/bin/Foo.Tests.dll";
    private const string TargetDirectory = "/work/repo/src/Foo.Tests/bin";

    private static TestRunRequest CreateRequest(string tier)
    {
        Assert.True(TierLimits.TryGet(tier, out TestTierLimit limit));
        return new TestRunRequest(Dotnet, Target, Results, Repository, "Foo.Tests", limit, TrxFileName: "Foo.Tests.trx", FilterMethods: []);
    }

    // #1128: every test process of a run gets the run root as SY11A_TEST_RUN_DIR, the retry's too, so the test
    // projects of one run can share one packed analyzer feed under it.
    [Fact]
    public void Plan_Retry_KeepsTheRunDirectory()
    {
        TestRunRequest first = CreateRequest("medium") with { RunDirectory = "/work/repo/artifacts/sy11a-test/run" };

        TestRunRequest retry = TestRetryPlanner.CreateRetry(
            first,
            new TestRunResult(ExitCode: 2, HardKilled: false, Output: string.Empty),
            [new TrxTestResult("N.A", "Failed", Message: null, MethodKey: "N.A")])!;

        Assert.Equal("/work/repo/artifacts/sy11a-test/run", TestProcessRunner.Plan(retry).RunDirectory);
    }

    [Fact]
    public void Plan_WithoutARunDirectory_CarriesNone() =>
        Assert.Null(TestProcessRunner.Plan(CreateRequest("medium")).RunDirectory);

    [Fact]
    public void Plan_Retry_AppendsFilterMethodPairsAndUsesTheRetryTrxAndDirectory()
    {
        TestRunRequest retry = TestRetryPlanner.CreateRetry(
            CreateRequest("medium"),
            new TestRunResult(ExitCode: 2, HardKilled: false, Output: string.Empty),
            [new TrxTestResult("N.A", "Failed", Message: null, MethodKey: "N.A"), new TrxTestResult("N.B", "Failed", Message: null, MethodKey: "N.B")])!;

        TestStartPlan plan = TestProcessRunner.Plan(retry);

        string retryDirectory = Path.Combine(Results, "retry");
        Assert.Equal(Dotnet, plan.FileName);
        Assert.DoesNotContain(plan.Arguments, argument => argument.Contains("bwrap", StringComparison.Ordinal));
        Assert.True(IndexOfPair(plan.Arguments, "--report-xunit-trx-filename", "Foo.Tests.retry.trx") >= 0);
        Assert.True(IndexOfPair(plan.Arguments, "--results-directory", retryDirectory) >= 0);
        Assert.Equal<IEnumerable<string>>(
            ["--filter-method", "N.A", "--filter-method", "N.B"],
            plan.Arguments.Skip(plan.Arguments.Count - 4));
    }

    // #902: the results directory is created through TreeDirectory, like
    // every directory a run makes below the root. A workspace that cannot
    // hold it — a plain file standing where the directory belongs, which
    // the bind walk above does not refuse — fails closed through the same
    // could-not-start sentinel: the project is not run.
    [Fact]
    public async Task Run_AResultsDirectoryThatCannotBeCreatedIsTheCouldNotStartAnswerAsync()
    {
        using TempDirectory root = new();
        string results = root.WriteFile("results", "I am a file, not a directory");
        Assert.True(TierLimits.TryGet("medium", out TestTierLimit limit));
        TestRunRequest request = new(
            Dotnet,
            Target,
            Path.Combine(results, "Foo.Tests"),
            root.Path,
            "Foo.Tests",
            limit,
            TrxFileName: "Foo.Tests.trx",
            FilterMethods: []);

        TestRunResult result = await TestProcessRunner.RunAsync(request, CancellationToken.None);

        Assert.Equal(-1, result.ExitCode);
        Assert.False(result.HardKilled);
        Assert.Contains("could not bind the results directory of Foo.Tests", result.Output, StringComparison.Ordinal);
        Assert.Equal("I am a file, not a directory", await File.ReadAllTextAsync(results, Token));
    }

    private static string[] ExpectedMtpArguments(string mtpTimeout)
    {
        return
        [
            "--results-directory", Results,
            "--report-xunit-trx", "--report-xunit-trx-filename", "Foo.Tests.trx",
            "--coverlet", "--coverlet-output-format", "cobertura",
            "--timeout", mtpTimeout,
        ];
    }

    // #951, #961: the start is the resolved bwrap of the trusted PATH entries through SandboxProgramTrust — never the
    // bare name. A host whose resolution is refused plans no start at all (null) and carries the refusal text instead.
    private static void AssertStartsTheResolvedBubblewrap(TestStartPlan plan)
    {
        SandboxProgramResolution resolution = SandboxProgramTrust.Resolve(PreflightChecks.BubblewrapExecutable, Repository);
        Assert.Equal(resolution.Path, plan.FileName, StringComparer.Ordinal);
        Assert.Equal(resolution.Refused, plan.Refused, StringComparer.Ordinal);
        if (plan.FileName is null)
        {
            return;
        }

        Assert.True(Path.IsPathFullyQualified(plan.FileName), "the sandbox is started by full path: " + plan.FileName);
        Assert.StartsWith(PreflightChecks.BubblewrapExecutable, Path.GetFileName(plan.FileName), StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_SmallTier_StartsBubblewrapWithTheExactSandboxSequence()
    {
        TestStartPlan plan = TestProcessRunner.Plan(CreateRequest("small"));

        string[] expected =
        [
            "--unshare-user", "--unshare-net", "--unshare-pid", "--unshare-ipc", "--new-session", "--die-with-parent",
            "--ro-bind", "/", "/",
            "--dev", "/dev",
            "--proc", "/proc",
            "--tmpfs", "/tmp",
            "--tmpfs", "/run",
            .. HomeTmpfsArguments.Each("--tmpfs"),
            "--ro-bind", Repository, Repository,
            "--overlay-src", TargetDirectory,
            "--tmp-overlay", TargetDirectory,
            "--bind", Results, Results,
            .. HomeTmpfsArguments.Each("--remount-ro"),
            "--setenv", "TMPDIR", "/tmp",
            "--setenv", "DOTNET_EnableDiagnostics", "0",
            "--setenv", "XDG_RUNTIME_DIR", "/tmp",
            "--unsetenv", "TESTINGPLATFORM_PIPE_DIRECTORY",
            "--unsetenv", "DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY",
            "--chdir", TargetDirectory,
            "--", Dotnet, Target,
            .. ExpectedMtpArguments("1m"),
        ];
        AssertStartsTheResolvedBubblewrap(plan);
        Assert.Equal<IEnumerable<string>>(expected, plan.Arguments);
        Assert.Equal(TargetDirectory, plan.WorkingDirectory);
    }

    [Fact]
    public void Plan_SmallTier_MountsTmpfsBeforeTheRepositoryAndTheRepositoryBeforeTheResults()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(CreateRequest("small")).Arguments;

        int tmpfs = IndexOfPair(arguments, "--tmpfs", "/tmp");
        int repository = IndexOfPair(arguments, "--ro-bind", Repository);
        int results = IndexOfPair(arguments, "--bind", Results);

        Assert.True(tmpfs >= 0);
        Assert.True(repository > tmpfs);
        Assert.True(results > repository);
    }

    // #1470: the host's /run (the Docker, libvirt, D-Bus and systemd-resolved sockets) is closed by a tmpfs right after the one
    // on /tmp and before the repository bind, so a checkout under /run/user/<uid> is bound back over it.
    [Fact]
    public void Plan_SmallTier_MountsTheRunTmpfsRightAfterTheTmpTmpfsAndBeforeTheRepository()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(CreateRequest("small")).Arguments;

        int tmp = IndexOfPair(arguments, "--tmpfs", "/tmp");
        int run = IndexOfPair(arguments, "--tmpfs", "/run");

        Assert.True(tmp >= 0);
        Assert.Equal(tmp + 2, run);
        Assert.True(IndexOfPair(arguments, "--ro-bind", Repository) > run);
    }

    [Fact]
    public void Plan_SmallTier_PutsTheTargetDirectoryOverlayAfterTheRepositoryBindAndBeforeTheResultsBind()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(CreateRequest("small")).Arguments;

        int repository = IndexOfPair(arguments, "--ro-bind", Repository);
        int overlaySource = IndexOfPair(arguments, "--overlay-src", TargetDirectory);
        int tmpOverlay = IndexOfPair(arguments, "--tmp-overlay", TargetDirectory);
        int results = IndexOfPair(arguments, "--bind", Results);

        Assert.False(string.Equals(Results, TargetDirectory, StringComparison.Ordinal));
        Assert.True(overlaySource > repository);
        Assert.Equal(overlaySource + 2, tmpOverlay);
        Assert.True(results > tmpOverlay);
    }

    [Fact]
    public void Plan_SmallTier_BindsOnlyTheResultsDirectoryWritable()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(CreateRequest("small")).Arguments;

        List<int> binds = [];
        for (int i = 0; i < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], "--bind", StringComparison.Ordinal))
            {
                binds.Add(i);
            }
        }

        int bind = Assert.Single(binds);
        Assert.Equal(Results, arguments[bind + 1]);
        Assert.Equal(Results, arguments[bind + 2]);
    }

    [Theory]
    [InlineData("medium", "5.5m")]
    [InlineData("large", "15m")]
    public void Plan_MediumAndLargeTiers_RunDotnetDirectlyWithoutSandboxOptions(string tier, string mtpTimeout)
    {
        TestStartPlan plan = TestProcessRunner.Plan(CreateRequest(tier));

        string[] expected = [Target, .. ExpectedMtpArguments(mtpTimeout)];
        Assert.Equal(Dotnet, plan.FileName);
        Assert.Equal<IEnumerable<string>>(expected, plan.Arguments);
        Assert.Equal(TargetDirectory, plan.WorkingDirectory);
        HashSet<string> sandboxOptions =
        [
            with(StringComparer.Ordinal),
            "--unshare-user", "--unshare-net", "--unshare-pid", "--unshare-ipc", "--new-session", "--die-with-parent", "--ro-bind", "--bind",
            "--dev", "--proc", "--tmpfs", "--remount-ro", "--setenv", "--unsetenv", "--chdir",
            "--overlay-src", "--tmp-overlay",
        ];
        Assert.DoesNotContain(plan.Arguments, argument => sandboxOptions.Contains(argument));
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("large")]
    public void Plan_MtpArguments_AreTheSameTailForSmallAndOtherTiers(string otherTier)
    {
        string[] small = [.. TestProcessRunner.Plan(CreateRequest("small")).Arguments];
        string[] other = [.. TestProcessRunner.Plan(CreateRequest(otherTier)).Arguments];

        string[] smallTail = small[(Array.LastIndexOf(small, Target) + 1)..];
        string[] otherTail = other[(Array.LastIndexOf(other, Target) + 1)..];

        // Only --timeout differs, and it is the tier's own MtpTimeout.
        Assert.Equal(smallTail.Length, otherTail.Length);
        Assert.Equal<IEnumerable<string>>(ExpectedMtpArguments("1m"), smallTail);
        Assert.Equal(smallTail[..^1], otherTail[..^1]);
        Assert.True(TierLimits.TryGet(otherTier, out TestTierLimit limit));
        Assert.Equal(limit.MtpTimeout, otherTail[^1]);
    }

    // #961's plan-level refusal row lives in ProgramsByFullPathAttackTests (Sy11a.Test.ProcessTests): planting a PATH
    // entry is process-global state, which this small-tier project's banned-symbol list (R-023) forbids in test code.

    private static int IndexOfPair(IReadOnlyList<string> arguments, string option, string value)
    {
        for (int i = 0; i < arguments.Count - 1; i++)
        {
            if (string.Equals(arguments[i], option, StringComparison.Ordinal)
                && string.Equals(arguments[i + 1], value, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    [Fact]
    public void BubblewrapNotAvailableMessage_NamesBubblewrapAndTheApparmorHint()
    {
        Assert.Contains("bubblewrap", PreflightChecks.BubblewrapNotAvailableMessage, StringComparison.Ordinal);
        Assert.Contains(
            "kernel.apparmor_restrict_unprivileged_userns=0",
            PreflightChecks.BubblewrapNotAvailableMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public void BubblewrapNotAvailableMessage_AsksForBubblewrapZeroPointTenOrLater()
        => Assert.Contains("0.10", PreflightChecks.BubblewrapNotAvailableMessage, StringComparison.Ordinal);

    // #1485: no .NET process in the small tier's sandbox opens a diagnostics socket or a debugger FIFO.
    [Fact]
    public void Plan_SmallTier_TurnsTheDotnetDiagnosticsOff()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(CreateRequest("small")).Arguments;

        int diagnostics = IndexOfPair(arguments, "--setenv", "DOTNET_EnableDiagnostics");

        Assert.True(diagnostics >= 0);
        Assert.Equal("0", arguments[diagnostics + 2], StringComparer.Ordinal);
    }

    // #1485: a repository root that contains a closed home folder ($HOME itself) would mount the host's folder back over
    // the tmpfs; the plan is refused before bwrap is resolved or started, with the gate guard's text and no arguments.
    [Fact]
    public void Plan_SmallTier_ARepositoryThatContainsAClosedHomeFolder_IsRefusedWithoutAStart()
    {
        IReadOnlyList<string> closed = BubblewrapArguments.ClosedHomeMounts();
        Assert.SkipWhen(closed.Count is 0, "this host has no ~/.cache, ~/.ssh, ~/.gnupg or TMPDIR under $HOME to close");
        string home = Path.GetDirectoryName(closed[0])!;

        TestStartPlan plan = TestProcessRunner.Plan(CreateRequest("small") with { RepositoryRoot = home });

        Assert.Null(plan.FileName);
        Assert.Equal(HomeTmpfsArguments.BindRefusal(home, closed[0]), plan.Refused, StringComparer.Ordinal);
        Assert.Empty(plan.Arguments);
    }
}
