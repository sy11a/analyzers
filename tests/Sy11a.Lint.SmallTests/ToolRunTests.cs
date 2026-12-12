using System.Text.Json.Nodes;

namespace Sy11a.Lint.SmallTests;

// #600: the first line of a failed exit-code assertion names the actual code and the first problem, because a flaky
// failure is often only kept as that line.
public sealed class ToolRunTests
{
    private static ToolRun Run(int exitCode, string stdout = "", string stderr = "", JsonNode? sarif = null) =>
        new("sy11a-lint check", exitCode, stdout, stderr, SarifPath: string.Empty, sarif);

    private static void AssertFirstLine(string expected, ToolRun run, int expectedExit = 0) => Assert.Equal(expected, run.FirstLine(expectedExit));

    private static JsonNode SarifWithNotification(string id, string text)
    {
        return JsonNode.Parse(
            $$$"""{"runs":[{"invocations":[{"toolExecutionNotifications":[{"descriptor":{"id":"{{{id}}}"},"message":{"text":"{{{text}}}"}}]}]}]}""")!;
    }

    [Fact]
    public void FirstLine_NamesTheActualCodeAndTheFirstNotification()
    {
        AssertFirstLine(
            "expected exit code 0, got 2: SY-BUILDLOG: the logger record is missing",
            Run(2, stdout: "## `SY-CA1822`: x", sarif: SarifWithNotification("SY-BUILDLOG", "the logger record is missing")));
    }

    [Fact]
    public void FirstLine_WithoutANotification_TakesTheFirstReportHeading()
    {
        AssertFirstLine(
            "expected exit code 0, got 1: ## `SY-CA1822`: A method could be static",
            Run(1, stdout: "sy11a-lint: 1 finding in 1 rule\n## `SY-CA1822`: A method could be static\n- `a.cs`:1: x"));
    }

    [Fact]
    public void FirstLine_WithoutANotification_TakesTheFirstProblemLineAndSkipsTheReportOnlyHeading()
    {
        AssertFirstLine(
            "expected exit code 0, got 2: SY-SANDBOX: bwrap failed",
            Run(2, stdout: "sy11a-lint: could not check\r\n## Report only (does not fail the gate)\r\nSY-SANDBOX: bwrap failed\r\n"));
    }

    [Fact]
    public void FirstLine_WithANotificationWithoutAnId_TakesItsText()
    {
        JsonNode sarif = JsonNode.Parse("""{"runs":[{"invocations":[{"toolExecutionNotifications":[{"message":{"text":"no id"}}]}]}]}""")!;

        Assert.Equal("expected exit code 0, got 2: no id", Run(2, sarif: sarif).FirstLine(0));
    }

    [Fact]
    public void FirstLine_WithAnEmptyRunsArray_FallsBackWithoutThrowing()
    {
        JsonNode sarif = JsonNode.Parse("""{"runs":[]}""")!;

        Assert.Equal("expected exit code 0, got 2.", Run(2, sarif: sarif).FirstLine(0));
    }

    [Fact]
    public void AssertExit_PutsTheNewFirstLineFirst()
    {
        ToolRun run = Run(2, sarif: SarifWithNotification("SY-BUILDLOG", "missing"));

        Exception failure = Assert.ThrowsAny<Exception>(() => run.AssertExit(0));

        Assert.StartsWith("expected exit code 0, got 2: SY-BUILDLOG: missing" + Environment.NewLine, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstLine_WithoutANotificationOrHeading_TakesTheFirstStderrLine()
    {
        ToolRun run = Run(2, stdout: "sy11a-lint: could not check", stderr: "\nretrying after: SY-BUILD\nmore");

        Assert.Equal("expected exit code 1, got 2: retrying after: SY-BUILD", run.FirstLine(1));
    }

    [Fact]
    public void FirstLine_WithNothingToName_EndsAfterTheCodes() =>
        Assert.Equal("expected exit code 0, got 2.", Run(2).FirstLine(0));

    [Fact]
    public void FirstProblem_IsOneBoundedLine()
    {
        string? problem = Run(2, stderr: new string('x', 400)).FirstProblem();

        Assert.NotNull(problem);
        Assert.Equal(303, problem.Length);
        Assert.EndsWith("...", problem, StringComparison.Ordinal);
    }
}
