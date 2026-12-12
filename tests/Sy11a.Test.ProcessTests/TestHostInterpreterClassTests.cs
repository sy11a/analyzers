using System.Diagnostics;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #1042: the test host (dotnet in the plain tiers) and the bwrap that starts the small tier must not
// inherit a loader, hook, profiler or shell word planted in the parent's environment: LD_PRELOAD
// would load into bwrap on the host before the sandbox exists. The gate's own words (the sandbox's
// --setenv flags, the MTP arguments) and the unrelated inherited variables stay. The rows read the
// start info, so no process starts; the process environment is global, so they share its collection.
[Collection(EnvironmentCollection.Name)]
public sealed class TestHostInterpreterClassTests : IDisposable
{
    private const string Kept = "SY11A_TESTHOST_KEPT";

    private static readonly string[] _planted =
    [
        "LD_PRELOAD",
        "LD_LIBRARY_PATH",
        "DOTNET_STARTUP_HOOKS",
        "CORECLR_PROFILER_PATH",
        "CORECLR_ENABLE_PROFILING",
        "DOTNET_ADDITIONAL_DEPS",
        "BASH_ENV",
        "NODE_OPTIONS",
        "CORECLR_PROFILER",
        "CORECLR_PROFILER_PATH_64",
    ];

    private static readonly string[] _lookAlikes =
    [
        "XLD_PRELOAD",
        "MY_LD_PRELOAD",
        "XCORECLR_PROFILER_PATH",
        "NODE_OPTIONS_X",
        "DOTNET_STARTUP_HOOKS_X",
        "BASH_ENV_X",
    ];

    private readonly Dictionary<string, string?> _original = [with(global::System.StringComparer.Ordinal)];

    public TestHostInterpreterClassTests()
    {
        foreach (string name in _planted.Append(Kept))
        {
            _original[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, "/tmp/planted-by-the-test");
        }

        foreach (string name in _lookAlikes)
        {
            _original[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, "kept");
        }
    }

    public void Dispose()
    {
        foreach (KeyValuePair<string, string?> entry in _original)
        {
            Environment.SetEnvironmentVariable(entry.Key, entry.Value);
        }
    }

    private static TestRunRequest Request(string tier)
    {
        Assert.True(TierLimits.TryGet(tier, out TestTierLimit limit));
        string checkout = Path.Combine(Path.GetTempPath(), "sy11a-checkout-" + Guid.NewGuid().ToString("N"));
        string target = Path.Combine(checkout, "t", "Foo.Tests.dll");
        return new TestRunRequest("/usr/share/dotnet/dotnet", target, Path.Combine(checkout, "results"), checkout, "Foo.Tests", limit, "Foo.Tests.trx", []);
    }

    [Theory]
    [InlineData("small", "/usr/bin/bwrap")]
    [InlineData("medium", "/usr/share/dotnet/dotnet")]
    [InlineData("large", "/usr/share/dotnet/dotnet")]
    public void CreateStartInfo_DoesNotHandThePlantedInterpreterClassToTheTestHost(string tier, string fileName)
    {
        TestStartPlan plan = TestProcessRunner.Plan(Request(tier));

        ProcessStartInfo startInfo = TestProcessRunner.CreateStartInfo(plan, fileName);

        foreach (string name in _planted)
        {
            Assert.False(startInfo.Environment.ContainsKey(name), name + " reached the " + tier + " tier's start info");
        }
    }

    [Theory]
    [InlineData("small", "/usr/bin/bwrap")]
    [InlineData("medium", "/usr/share/dotnet/dotnet")]
    public void CreateStartInfo_KeepsTheGatesOwnWordsAndTheUnrelatedInheritedVariables(string tier, string fileName)
    {
        TestStartPlan plan = TestProcessRunner.Plan(Request(tier));

        ProcessStartInfo startInfo = TestProcessRunner.CreateStartInfo(plan, fileName);

        Assert.Equal("/tmp/planted-by-the-test", startInfo.Environment[Kept]);
        Assert.True(startInfo.Environment.ContainsKey("PATH"));
        Assert.Contains(startInfo.ArgumentList, argument => string.Equals(argument, "--coverlet", StringComparison.Ordinal));
        Assert.Equal(plan.Arguments, startInfo.ArgumentList);
    }

    [Fact]
    public void CreateStartInfo_KeepsTheSandboxsOwnTmpdirWord()
    {
        TestStartPlan plan = TestProcessRunner.Plan(Request("small"));

        ProcessStartInfo startInfo = TestProcessRunner.CreateStartInfo(plan, "/usr/bin/bwrap");

        List<string> arguments = [.. startInfo.ArgumentList];
        int tmpdir = arguments.FindIndex(argument => string.Equals(argument, "TMPDIR", StringComparison.Ordinal));
        Assert.True(tmpdir > 0);
        Assert.Equal("--setenv", arguments[tmpdir - 1]);
        Assert.Equal("/tmp", arguments[tmpdir + 1]);
    }

    [Theory]
    [InlineData("small", "/usr/bin/bwrap")]
    [InlineData("medium", "/usr/share/dotnet/dotnet")]
    public void CreateStartInfo_KeepsTheLookAlikeNames(string tier, string fileName)
    {
        TestStartPlan plan = TestProcessRunner.Plan(Request(tier));

        ProcessStartInfo startInfo = TestProcessRunner.CreateStartInfo(plan, fileName);

        Assert.All(_lookAlikes, name => Assert.Equal("kept", startInfo.Environment[name]));
    }

    // #1128: every test process of a run gets the run root as SY11A_TEST_RUN_DIR (the plain tiers and the sandboxed
    // one alike), so the test projects of one run can share one packed analyzer feed under it.
    [Theory]
    [InlineData("small", "/usr/bin/bwrap")]
    [InlineData("medium", "/usr/share/dotnet/dotnet")]
    [InlineData("large", "/usr/share/dotnet/dotnet")]
    public void CreateStartInfo_ExportsTheRunDirectoryToTheTestProcess(string tier, string fileName)
    {
        TestRunRequest request = Request(tier) with { RunDirectory = "/work/repo/artifacts/sy11a-test/run" };

        ProcessStartInfo startInfo = TestProcessRunner.CreateStartInfo(TestProcessRunner.Plan(request), fileName);

        Assert.Equal("/work/repo/artifacts/sy11a-test/run", startInfo.Environment["SY11A_TEST_RUN_DIR"]);
        Assert.Equal("SY11A_TEST_RUN_DIR", TestProcessRunner.RunDirectoryVariable);
    }

    // #1479: every tier's test process gets a stdin of its own (a pipe the runner closes right after the start), never the
    // caller's terminal or stdin.
    [Theory]
    [InlineData("small", "/usr/bin/bwrap")]
    [InlineData("medium", "/usr/share/dotnet/dotnet")]
    [InlineData("large", "/usr/share/dotnet/dotnet")]
    public void CreateStartInfo_RedirectsTheStandardInputOfTheTestProcess(string tier, string fileName)
    {
        ProcessStartInfo startInfo = TestProcessRunner.CreateStartInfo(TestProcessRunner.Plan(Request(tier)), fileName);

        Assert.True(startInfo.RedirectStandardInput, "the " + tier + " tier's test process inherits the caller's stdin");
    }

    [Fact]
    public void BubblewrapProbeStartInfo_DoesNotHandThePlantedInterpreterClassToHostBwrap()
    {
        ProcessStartInfo startInfo = PreflightChecks.BubblewrapProbeStartInfo("/usr/bin/bwrap", "/usr/bin/true");

        foreach (string name in _planted)
        {
            Assert.False(startInfo.Environment.ContainsKey(name), name + " reached the bubblewrap probe");
        }

        Assert.Equal("/tmp/planted-by-the-test", startInfo.Environment[Kept]);
        Assert.All(_lookAlikes, name => Assert.Equal("kept", startInfo.Environment[name]));
    }
}
