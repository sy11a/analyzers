namespace Sy11a.Gate.Tests;

/// <summary>
/// The writer a gate binds (GateReportWriter): its console output carries the snippet by default and never when the gate
/// binds it off. The console is process wide, so these rows share the console collection.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class GateReportWriterSnippetTests
{
    private sealed class DefaultWriter() : GateReportWriter(SourceSnippetSwitchTests.ToolName, typeof(DefaultWriter).Assembly);

    private sealed class SnippetFreeWriter() : GateReportWriter(SourceSnippetSwitchTests.ToolName, typeof(SnippetFreeWriter).Assembly, showSourceSnippets: false);

    [Fact]
    public async Task WriteAndReport_ThroughTheDefaultWriter_PrintsTheSnippetAsync()
    {
        using TempDirectory root = SourceSnippetSwitchTests.RepositoryWithTheLine();
        DefaultWriter writer = new();
        string output = root.Combine("artifacts", "check.sarif");

        ConsoleRun run = await ConsoleRedirect.RunAsync(() => Task.FromResult(writer.WriteAndReport(SourceSnippetSwitchTests.ReportOf(), output, root.Path)));

        Assert.Equal(1, run.ExitCode);
        Assert.Contains(SourceSnippetSwitchTests.Snippet, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryWriteOfTheSnippetFreeWriter_PrintsNoSnippetAsync()
    {
        using TempDirectory root = SourceSnippetSwitchTests.RepositoryWithTheLine();
        SnippetFreeWriter writer = new();

        ConsoleRun landed = await ConsoleRedirect.RunAsync(() => Task.FromResult(writer.WriteAndReport(SourceSnippetSwitchTests.ReportOf(), root.Combine("a", "check.sarif"), root.Path)));
        ConsoleRun written = await ConsoleRedirect.RunAsync(() => Task.FromResult(writer.Write(SourceSnippetSwitchTests.ReportOf(), root.Combine("b", "check.sarif"), root.Path).ExitCode));
        ConsoleRun unknownRoot = await ConsoleRedirect.RunAsync(() => Task.FromResult(writer.WriteForUnknownRoot(SourceSnippetSwitchTests.ReportOf(), output: null, root.Path)));

        Assert.All([landed, written, unknownRoot], static run =>
        {
            Assert.Equal(1, run.ExitCode);
            Assert.Contains("- `src/A.cs`:2: the message", run.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("zzqsnippet", run.Output, StringComparison.Ordinal);
        });
    }
}
