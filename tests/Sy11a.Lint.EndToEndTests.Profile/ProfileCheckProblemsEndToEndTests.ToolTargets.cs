namespace Sy11a.Lint.EndToEndTests;

// The profile run refuses a tool targets file whose bytes differ from the build's (decision 0009, #472): RequireTargetsFile
// raises SY-WORKSPACE (exit 2, a report with the problem) before any build. The tool runs from a copy of its own files so the
// shared test output stays as the build wrote it.
public sealed partial class ProfileCheckProblemsEndToEndTests
{
    [Theory]
    [InlineData("sy11a.inject.targets")]
    [InlineData("sy11a-lint.targets")]
    public async Task TargetsFileNextToTheToolWithOtherBytes_IsExitTwoWithTheMismatchInTheReportAsync(string name)
    {
        string tool = ToolHarness.CopyTool(Path.Combine(E2eRoot.Path, "sy11a-lint-tool-" + Guid.NewGuid().ToString("N")));
        try
        {
            await File.AppendAllTextAsync(Path.Combine(tool, name), "<!-- tampered -->\n", TestContext.Current.CancellationToken);

            ToolRun run = await ToolHarness.RunAsync(["check", "--changed", "--workspace", repo.Workspace], repo.ToolEnvironment(), tool);

            run.AssertExit(2);
            string output = run.Stdout + run.Stderr + await ReportTextAsync(run);
            Assert.Contains($"SY-TRUST: {name} at {Path.Combine(tool, name)} does not match the hash sy11a-lint was built with", output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tool, recursive: true);
        }
    }

    [Fact]
    public async Task TargetsFileNextToTheToolThatIsNotTampered_PassesTheHashCheckAsync()
    {
        string tool = ToolHarness.CopyTool(Path.Combine(E2eRoot.Path, "sy11a-lint-tool-" + Guid.NewGuid().ToString("N")));
        try
        {
            ToolRun run = await ToolHarness.RunAsync(["check", "--changed", "--workspace", repo.Workspace], repo.ToolEnvironment(), tool);

            string output = run.Stdout + run.Stderr + await ReportTextAsync(run);
            Assert.DoesNotContain("does not match the hash sy11a-lint was built with", output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tool, recursive: true);
        }
    }

    // The report the run names on stdout (an empty string when it wrote none).
    private static async Task<string> ReportTextAsync(ToolRun run)
    {
        string? line = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.StartsWith("report: ", StringComparison.Ordinal));
        string path = line is null ? string.Empty : line["report: ".Length..];
        return File.Exists(path) ? await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken) : string.Empty;
    }
}
