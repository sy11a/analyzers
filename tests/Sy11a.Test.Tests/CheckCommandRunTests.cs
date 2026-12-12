using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// `CheckCommand.RunAsync` in-process, on the exits it takes before any restore or build: a target that does not
// exist, and a target that names no entry file (the SY-GRAPH report of the graph-target resolve, #219), in --full and
// in --affected mode. The tool's own targets file and build logger sit next to the test assembly, so the run passes
// those guards and reaches the dispatch; a missing one cannot be staged here without breaking the shared test output.
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandRunTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(string target, string? output, bool affected)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using StringWriter stdout = new();
        await using StringWriter stderr = new();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            int exitCode = await CheckCommand.RunAsync(target, output, affected, baseRefOverride: null, CheckRunOptions.Default, TestContext.Current.CancellationToken);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static (string Id, string Mode) ToolProblemOf(string sarifPath)
    {
        (string id, _, string mode) = SarifToolProblem.Of(sarifPath);
        return (id, mode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_target_that_does_not_exist_exits_2_with_the_message_and_writes_nothingAsync(bool affected)
    {
        string missing = _temp.Combine("no-such-target");
        string output = _temp.Combine("out", "check.sarif");

        (int exitCode, string stdout, string stderr) = await RunAsync(missing, output, affected);

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-test: target not found: " + missing + Environment.NewLine, stderr);
        Assert.Empty(stdout);
        Assert.False(Directory.Exists(_temp.Combine("out")));
    }

    [Fact]
    public async Task A_relative_target_that_does_not_exist_is_named_as_givenAsync()
    {
        string relative = "no-such-target-" + Guid.NewGuid().ToString("N");

        (int exitCode, _, string stderr) = await RunAsync(relative, _temp.Combine("check.sarif"), affected: false);

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-test: target not found: " + relative + Environment.NewLine, stderr);
    }

    [Theory]
    [InlineData(false, "full")]
    [InlineData(true, "affected")]
    public async Task A_target_that_names_no_entry_file_is_a_graph_report_with_exit_2Async(bool affected, string mode)
    {
        string notes = _temp.WriteFile("notes.txt", "not a project");
        string output = _temp.Combine("out", "check.sarif");

        (int exitCode, string stdout, _) = await RunAsync(notes, output, affected);

        Assert.Equal(2, exitCode);
        Assert.True(File.Exists(output));
        Assert.Equal(("SY-GRAPH", mode), ToolProblemOf(output));
        Assert.Equal("sarif: " + output, ReportRefusal.LastLine(stdout));
    }

    [Fact]
    public async Task A_directory_without_an_entry_file_is_a_graph_report_with_exit_2Async()
    {
        string empty = _temp.Combine("empty");
        _ = Directory.CreateDirectory(empty);
        string output = _temp.Combine("out", "check.sarif");

        (int exitCode, _, _) = await RunAsync(empty, output, affected: false);

        Assert.Equal(2, exitCode);
        Assert.Equal(("SY-GRAPH", "full"), ToolProblemOf(output));
    }
}
