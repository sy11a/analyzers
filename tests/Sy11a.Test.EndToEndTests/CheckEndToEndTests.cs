using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// `sy11a-test check --affected` end to end on a real repository: the small sandbox (S-1), flaky tests (S-3) and a
/// sandbox program the ownership check refuses (S-5, #961). The scenarios share one repository and run one after the
/// other.
/// </summary>
public sealed partial class CheckEndToEndTests : IClassFixture<GateRepoFixture>
{
    private const string PassingSmallTest = """
        namespace Probe.SmallTests;

        public sealed class NetworkTests
        {
            [Fact]
            public void Add_sums_both_operands() => Assert.Equal(4, Calculator.Add(2, 2));
        }
        """;

    private readonly GateRepoFixture _repo;

    public CheckEndToEndTests(GateRepoFixture repo) => _repo = repo;

    // S-1: the small test reaches a listener on the host's loopback; the sandbox (--unshare-net) cannot.
    [Fact]
    public async Task Small_test_cannot_reach_the_host_network_inside_the_sandboxAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await _repo.ResetAsync();

        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // The control: the same connect from the test process succeeds, so the failure below comes from the sandbox.
        using (TcpClient control = new())
        {
            await control.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
            Assert.True(control.Connected);
        }

        _repo.Replace(GateRepoFixture.SmallTest, "Port = 0;", $"Port = {port.ToString(CultureInfo.InvariantCulture)};");
        _repo.Replace(GateRepoFixture.FlakyTest, "Marker = \"\";", $"Marker = \"{_repo.NewMarkerPath()}\";");
        await _repo.CommitBaselineAsync();
        _repo.Append(GateRepoFixture.LibSource);
        await _repo.CommitChangeAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.Check(environment: null, "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonNode failure = Assert.Single(run.Results("SYT-FAIL"));
        Assert.Contains("Connect_to_the_host_listener_succeeds", CheckRun.Message(failure), StringComparison.Ordinal);
        Assert.Contains("Lib.SmallTests", CheckRun.Uri(failure), StringComparison.Ordinal);
        Assert.Equal("error", CheckRun.Level(failure));

        // The report-only sections and the SARIF come with the same run.
        Assert.Contains("## Test pyramid (report only)", run.Output, StringComparison.Ordinal);
        Assert.Contains("## Slowest tests (report only)", run.Output, StringComparison.Ordinal);
        Assert.NotNull(run.LoadSarif());
    }

    // S-3 (a): the change edits the flaky test itself, so its flakiness is an error.
    [Fact]
    public async Task Flaky_test_touched_by_the_change_is_an_errorAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await PrepareFlakyBaselineAsync();

        _repo.Replace(GateRepoFixture.FlakyTest, "first execution fails by design", "first execution fails by design (edited)");
        await _repo.CommitChangeAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.Check(environment: null, "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonNode flaky = Assert.Single(run.Results("SYT-FLAKY"));
        Assert.Equal("error", CheckRun.Level(flaky));
        Assert.Contains("Fails_on_the_first_execution_and_passes_on_the_second", CheckRun.Message(flaky), StringComparison.Ordinal);
        Assert.Empty(run.Results("SYT-FAIL"));
        Assert.Contains("## Test pyramid (report only)", run.Output, StringComparison.Ordinal);
        Assert.NotNull(run.LoadSarif());
    }

    // S-3 (b): the same flakiness in a test the change does not touch is a note and leaves the run clean.
    [Fact]
    public async Task Flaky_test_untouched_by_the_change_is_a_noteAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await PrepareFlakyBaselineAsync();

        _repo.Append(GateRepoFixture.LibSource);
        await _repo.CommitChangeAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.Check(environment: null, "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 0, run.Describe());
        JsonNode flaky = Assert.Single(run.Results("SYT-FLAKY"));
        Assert.Equal("note", CheckRun.Level(flaky));
        Assert.Contains("Fails_on_the_first_execution_and_passes_on_the_second", CheckRun.Message(flaky), StringComparison.Ordinal);
        Assert.Empty(run.Results("SYT-FAIL"));
    }

    // S-5 (#961): a fake bwrap in a user-writable directory on the PATH is refused by the preflight's ownership check
    // before anything starts — the fake never runs. Exit 2, the refusal text (the plant's directory and the violated
    // ownership condition) under SYT-PREFLIGHT, and nothing runs: no results directory, no trx.
    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Unavailable_sandbox_stops_the_run_before_anything_runsAsync()
    {
        await _repo.ResetAsync();
        string fakeBwrap = Path.Combine(_repo.FakeBinDirectory, "bwrap");
        string fakeRan = _repo.NewMarkerPath();
        await File.WriteAllTextAsync(fakeBwrap, "#!/bin/sh\n: > '" + fakeRan + "'\nexit 0\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(fakeBwrap, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        _repo.Append(GateRepoFixture.LibSource);
        await _repo.CommitChangeAsync();

        string path = _repo.FakeBinDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        CheckRun run = await ToolHarness.RunAsync(_repo.Check(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = path },
            "--affected",
            "--base",
            "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYT-PREFLIGHT", run.Output, StringComparison.Ordinal);
        Assert.Contains(_repo.FakeBinDirectory, run.Output, StringComparison.Ordinal);
        Assert.Contains("is owned by uid", run.Output, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", run.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(run.SarifPath), run.Describe());

        string runDirectory = Path.Combine(_repo.Root, "artifacts", "sy11a-test", "run");
        Assert.False(Directory.Exists(runDirectory), "a results directory exists although nothing should have run: " + runDirectory);
        Assert.Empty(Directory.GetFiles(_repo.Root, "*.trx", SearchOption.AllDirectories));
        Assert.False(File.Exists(fakeRan), "the fake bwrap ran although the preflight refused it.");
    }

    // The scenario baseline of S-3: the small test no longer needs the network (the sandbox is not under test here) and
    // the flaky test gets a marker of its own, so it fails on its first execution of this scenario only.
    private async Task PrepareFlakyBaselineAsync()
    {
        await _repo.ResetAsync();
        _repo.Write(GateRepoFixture.SmallTest, PassingSmallTest);
        _repo.Replace(GateRepoFixture.FlakyTest, "Marker = \"\";", $"Marker = \"{_repo.NewMarkerPath()}\";");
        await _repo.CommitBaselineAsync();
    }
}
