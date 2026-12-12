using System.CommandLine;

namespace Sy11a.Cli.SmallTests;

/// <summary>
/// The shared entry point of the tools (Sy11a.Cli.ToolEntry): a refused command line goes to the tool's own usage-error
/// report and its exit is the run's (exit 2 for every gate's report), a parsed one is invoked and answers the action's exit,
/// and a failure nobody planned for - in the build of the root or in the action - is the "&lt;tool&gt;: internal error" line on
/// stderr and exit 2, while a cancellation is handed back to the tool. The tool here is a hand-written one; the console is
/// process wide, so the rows that reach it run in one collection that nothing runs beside.
/// </summary>
[Collection(ToolEntryConsoleSerial.Name)]
public sealed class ToolEntryTests
{
    private const string Tool = "sy11a-fake";

    // A tool with one `go` command whose action does what the row asks, and a usage report that records the refused
    // command line and answers 2.
    private sealed class FakeEntry(Func<int> action, bool throwOnBuild = false) : IToolEntry
    {
        public List<IReadOnlyList<string>> UsageReports { get; } = [];

        public RootCommand Build()
        {
            if (throwOnBuild)
            {
                throw new InvalidOperationException("the root cannot be built");
            }

            Command go = new("go");
            go.SetAction(_ => action());
            return [with("a fake tool"), go];
        }

        public Task<int> ReportUsageErrorAsync(RootCommand root, ParseResult parseResult, IReadOnlyList<string> args)
        {
            Assert.NotEmpty(parseResult.Errors);
            UsageReports.Add(args);
            return Task.FromResult(2);
        }
    }

    private static async Task<(int ExitCode, string Error)> RunAsync(IToolEntry entry, params string[] args)
    {
        (int exitCode, _, string error) = await ConsoleCapture.RunAsync(async () => await ToolEntry.RunAsync(Tool, entry, args));
        return (exitCode, error);
    }

    [Fact]
    public async Task A_parsed_command_line_answers_the_exit_of_its_actionAsync()
    {
        FakeEntry entry = new(static () => 7);

        (int exitCode, string error) = await RunAsync(entry, "go");

        Assert.Equal(7, exitCode);
        Assert.Empty(error);
        Assert.Empty(entry.UsageReports);
    }

    [Fact]
    public async Task A_refused_command_line_goes_to_the_tools_usage_report_and_answers_its_exitAsync()
    {
        FakeEntry entry = new(static () => 7);

        (int exitCode, _) = await RunAsync(entry, "go", "--unknown");

        Assert.Equal(2, exitCode);
        IReadOnlyList<string> args = Assert.Single(entry.UsageReports);
        Assert.Equal(["go", "--unknown"], args, StringComparer.Ordinal);
    }

    [Fact]
    public async Task An_exception_in_the_action_is_the_tools_internal_error_and_exit_2Async()
    {
        FakeEntry entry = new(static () => throw new InvalidOperationException("the action broke"));

        (int exitCode, string error) = await RunAsync(entry, "go");

        Assert.Equal(2, exitCode);
        Assert.StartsWith("sy11a-fake: internal error: System.InvalidOperationException: the action broke", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_exception_while_the_root_is_built_is_the_tools_internal_error_and_exit_2Async()
    {
        FakeEntry entry = new(static () => 0, throwOnBuild: true);

        (int exitCode, string error) = await RunAsync(entry, "go");

        Assert.Equal(2, exitCode);
        Assert.StartsWith("sy11a-fake: internal error: System.InvalidOperationException: the root cannot be built", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancellation_is_handed_back_to_the_toolAsync()
    {
        FakeEntry entry = new(static () => throw new OperationCanceledException("cancelled"));

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await RunAsync(entry, "go"));
    }

    [Theory]
    [InlineData(false, "sy11a-fake: internal error")]
    [InlineData(true, "sy11a-fake: internal error: System.InvalidOperationException: the reason")]
    public void The_report_names_the_tool_then_the_type_and_message_of_the_failure_and_exits_2(bool withException, string firstLine)
    {
        InvalidOperationException? exception = withException ? new("the reason") : null;
        using StringWriter error = new();

        Assert.Equal(2, ToolEntry.ReportUnexpected(Tool, exception, error));
        string[] lines = error.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        // The full text of the failure follows its one-line summary; a report without one is the line alone.
        string[] expected = exception is null ? [firstLine] : [firstLine, .. exception.ToString().Split(Environment.NewLine)];
        Assert.Equal(expected, lines, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Null_arguments_are_refusedAsync()
    {
        FakeEntry entry = new(static () => 0);

        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await ToolEntry.RunAsync(null!, entry, []));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await ToolEntry.RunAsync(Tool, null!, []));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await ToolEntry.RunAsync(Tool, entry, null!));
    }
}
