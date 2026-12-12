using System.Text.Json.Nodes;
using Sy11a.Gate;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// #456 (0001 R-061) end to end: `check --full` reports SYT-UNTESTED for a production project that no test project
/// references, and the run fails.
/// </summary>
public sealed partial class CheckEndToEndTests
{
    private const string OtherProject = "src/Lib.Other/Lib.Other.csproj";

    // Lib.SmallTests references Lib; nothing references Lib.Other. Only the small project is left (no Docker needed) and
    // its test passes, so the untested library is the only thing that can fail the run.
    [Fact]
    public async Task Full_run_reports_a_production_project_no_test_project_references_and_failsAsync()
    {
        await _repo.ResetAsync();
        _repo.RemoveProject("Lib.MediumTests");
        _repo.RemoveProject("Lib.LargeTests");
        _repo.Write(GateRepoFixture.SmallTest, PassingSmallTest);
        await _repo.CommitBaselineAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.Check(environment: null, "--full"));

        JsonNode untested = Assert.Single(run.Results("SYT-UNTESTED"));
        Assert.Equal(OtherProject, CheckRun.Uri(untested));
        Assert.Equal("error", CheckRun.Level(untested));
        Assert.Contains(OtherProject, CheckRun.Message(untested), StringComparison.Ordinal);
        Assert.Contains("0001 R-061", CheckRun.Message(untested), StringComparison.Ordinal);
        Assert.Empty(run.Results("SYT-FAIL"));
        Assert.True(run.ExitCode is CheckExitCodes.Findings, run.Describe());
    }
}
