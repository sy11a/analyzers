using System.Text.Json.Nodes;
using Sy11a.Gate;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// #219 end to end: `check --affected` takes a project file as the target, like `--full`; the graph is the project's
/// reference closure.
/// </summary>
public sealed partial class CheckEndToEndTests
{
    private const string OtherSource = "src/Lib.Other/Greeter.cs";

    // Lib.SmallTests references Lib only. The change edits Lib (inside the closure) and Lib.Other (a production project of
    // the solution that no test project references, so outside the closure): the run selects Lib.SmallTests, and the file
    // outside the closure counts nowhere and gets no finding or note.
    [Fact]
    public async Task Affected_run_with_a_project_target_selects_its_closure_and_ignores_a_change_outside_itAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await _repo.ResetAsync();
        _repo.Write(GateRepoFixture.SmallTest, PassingSmallTest);
        await _repo.CommitBaselineAsync();

        _repo.Append(GateRepoFixture.LibSource);
        _repo.Append(OtherSource);
        await _repo.CommitChangeAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.CheckTarget(
            _repo.FullPath("src/Lib.SmallTests/Lib.SmallTests.csproj"),
            environment: null,
            "--affected",
            "--base",
            "origin/master"));

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Contains("the 1 test project(s) this affected run executed", run.Output, StringComparison.Ordinal);
        string runDirectory = Path.Combine(_repo.Root, "artifacts", "sy11a-test", "run");
        string[] trxFiles = Directory.GetFiles(runDirectory, "*.trx", SearchOption.AllDirectories);
        Assert.Contains(trxFiles, f => f.Contains("Lib.SmallTests", StringComparison.Ordinal));
        Assert.DoesNotContain(trxFiles, f => f.Contains("Lib.MediumTests", StringComparison.Ordinal));
        Assert.DoesNotContain(trxFiles, f => f.Contains("Lib.LargeTests", StringComparison.Ordinal));

        Assert.DoesNotContain("Lib.Other", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Greeter", run.Output, StringComparison.Ordinal);
        JsonArray results = run.LoadSarif()["runs"]![0]!["results"]!.AsArray();
        Assert.DoesNotContain(results, r => r!.ToJsonString().Contains("Lib.Other", StringComparison.Ordinal));
        Assert.Empty(run.Results("SYT-FAIL"));
    }

    // #396: the closure's projects must reach the facts, so a changed executable line in Lib that no test executes is
    // measured and reported, not silently dropped.
    [Fact]
    public async Task Affected_run_with_a_project_target_reports_an_uncovered_change_inside_its_closureAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await _repo.ResetAsync();
        _repo.Write(GateRepoFixture.SmallTest, PassingSmallTest);
        await _repo.CommitBaselineAsync();

        _repo.Replace(
            GateRepoFixture.LibSource,
            "public static int Add(int left, int right) => left + right;",
            "public static int Add(int left, int right) => left + right;\n\n    public static int Subtract(int left, int right) => left - right;");
        await _repo.CommitChangeAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.CheckTarget(
            _repo.FullPath("src/Lib.SmallTests/Lib.SmallTests.csproj"),
            environment: null,
            "--affected",
            "--base",
            "origin/master"));

        JsonNode coverage = Assert.Single(run.Results("SYT-COVERAGE"), r => CheckRun.Uri(r) == GateRepoFixture.LibSource);
        Assert.Equal("error", CheckRun.Level(coverage));
        Assert.Contains("uncovered changed lines here", CheckRun.Message(coverage), StringComparison.Ordinal);
        Assert.Empty(run.Results("SYT-FAIL"));
    }

    // `src` holds only subdirectories, so the target resolves to no solution or project file: the run stops with an
    // affected-mode SY-GRAPH report before git is read.
    [Fact]
    public async Task Affected_run_with_a_directory_target_without_a_project_file_fails_with_a_graph_problemAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await _repo.ResetAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.CheckTarget(
            _repo.FullPath("src"),
            environment: null,
            "--affected",
            "--base",
            "origin/master"));

        Assert.True(run.ExitCode is CheckExitCodes.ToolFailure, run.Describe());
        JsonNode invocation = run.LoadSarif()["runs"]![0]!["invocations"]![0]!;
        JsonNode problem = Assert.Single(invocation["toolExecutionNotifications"]!.AsArray())!;
        Assert.Equal("SY-GRAPH", (string)problem["descriptor"]!["id"]!);
        Assert.Contains("the directory has no / several project or solution files", (string)problem["message"]!["text"]!, StringComparison.Ordinal);
        Assert.Equal("affected", (string)invocation["properties"]!["sy11a.mode"]!);
    }
}
