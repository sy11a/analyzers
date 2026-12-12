using System.Text.Json.Nodes;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// R-082 end to end: a changed method of cyclomatic complexity 10 that only a medium test exercises, in a project a
/// small test project references: an error.
/// </summary>
public sealed partial class CheckEndToEndTests
{
    private const string ComplexCalculator = """
        namespace Probe;

        public static class Calculator
        {
            public static int Add(int left, int right) => left + right;

            public static int Classify(int value)
            {
                int score = 0;
                score += value > 1 ? 1 : 0;
                score += value > 2 ? 1 : 0;
                score += value > 3 ? 1 : 0;
                score += value > 4 ? 1 : 0;
                score += value > 5 ? 1 : 0;
                score += value > 6 ? 1 : 0;
                score += value > 7 ? 1 : 0;
                score += value > 8 ? 1 : 0;
                score += value > 9 ? 1 : 0;
                return score;
            }
        }
        """;

    private const string MediumClassifyTest = """
        namespace Probe.MediumTests;

        public sealed class ClassifyTests
        {
            [Fact]
            public void Classify_scores_zero_for_zero() => Assert.Equal(0, Calculator.Classify(0));
        }
        """;

    [Fact]
    public async Task Complex_method_covered_only_by_a_medium_test_in_a_small_tested_project_is_an_error_and_the_run_failsAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await PrepareFlakyBaselineAsync();

        _repo.Write(GateRepoFixture.LibSource, ComplexCalculator);
        _repo.Write("src/Lib.MediumTests/ClassifyTests.cs", MediumClassifyTest);
        await _repo.CommitChangeAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.Check(environment: null, "--affected", "--base", "origin/master"));

        // Lib.SmallTests references Lib, so the project is small-tested and R-082 is an error.
        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.True(
            File.Exists(Path.Combine(ToolLocation.Directory, "Sy11a.Gate.BuildLogger.dll")),
            "the build logger is not next to the tool: " + ToolLocation.Directory);
        JsonNode complex = Assert.Single(run.Results("SYT-COMPLEX"));
        Assert.Equal("error", CheckRun.Level(complex));
        Assert.Contains("Probe.Calculator.Classify(int)", CheckRun.Message(complex), StringComparison.Ordinal);
        Assert.Contains("cyclomatic complexity 10", CheckRun.Message(complex), StringComparison.Ordinal);
        Assert.Contains("small tests cover 0.0% of its branches", CheckRun.Message(complex), StringComparison.Ordinal);
        Assert.DoesNotContain("report only: no small test project references", CheckRun.Message(complex), StringComparison.Ordinal);
        Assert.Equal(GateRepoFixture.LibSource, CheckRun.Uri(complex));
        Assert.Empty(run.Results("SYT-FAIL"));
    }
}
