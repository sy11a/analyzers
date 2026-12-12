using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// #995 item 3 through the real tool: on a run whose effective user is root the lint prints
/// "sy11a-lint: advisory: {notice}" on stderr before the run, and on every other run it prints nothing of the kind; either
/// way the run is the run it would have been — a clean fixture exits 0 with a clean report — and the notice is a notice of the
/// terminal only: it is not in the SARIF. The expectation follows the tool's own user (the gate's public
/// <c>CurrentMessage</c>, which the unit rows pin against the uid), so the row holds on a root host and on a user's.
/// </summary>
public sealed class RootAdvisoryEndToEndTests(PackedPolicy policy) : IDisposable
{
    private readonly CheckRepo _repo = new(policy);

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task TheAdvisory_IsOnStderrOnlyForARootRun_AndChangesNeitherTheExitNorTheReportAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(0);
        Assert.Equal("clean", Property(run.Sarif, "sy11a.status"));
        Assert.DoesNotContain("advisory", run.Sarif.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("advisory:", run.Stdout, StringComparison.Ordinal);
        string[] advisoryLines = [.. run.Stderr.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.Contains("advisory:", StringComparison.Ordinal))];
        if (Sy11a.Gate.RootUserAdvisory.CurrentMessage() is { } notice)
        {
            Assert.Equal(["sy11a-lint: advisory: " + notice], advisoryLines, StringComparer.Ordinal);
        }
        else
        {
            Assert.Empty(advisoryLines);
        }
    }
}
