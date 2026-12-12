using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #345: the R-080 to R-082 section is report only. `CheckCommand` hands it to `CheckReportWriter.WriteFinalReport`
// only as `reportSections`, so the guarantee is checked one seam below `check --full`: the same call with the
// real section and with an empty one gives the same exit code, the same SARIF bytes and the same console output
// bar the section itself.
[Collection(ConsoleCollection.Name)]
public sealed class ReportOnlySectionTests : IDisposable
{
    private readonly FullScenario _withRows = new();
    private readonly FullScenario _unreadable = new();
    private readonly TempDirectory _out = new();

    public void Dispose()
    {
        _withRows.Dispose();
        _unreadable.Dispose();
        _out.Dispose();
    }

    [Theory]
    [InlineData("clean", 0)]
    [InlineData("note", 0)]
    [InlineData("error", 1)]
    [InlineData("problem", 2)]
    public async Task TheReportOnlySection_ChangesNeitherTheExitCodeNorTheSarif_AndIsOnlyAppendedToTheConsoleAsync(string run, int expectedExit)
    {
        string section = BuildRealSection();
        string sarifWith = _out.Combine("with", "check.sarif");
        string sarifWithout = _out.Combine("without", "check.sarif");
        (IReadOnlyList<Finding> findings, IReadOnlyList<ToolProblem> problems) = RunResult(run);

        (int exitWith, string consoleWith) = await WriteAsync(findings, problems, sarifWith, section);
        (int exitWithout, string consoleWithout) = await WriteAsync(findings, problems, sarifWithout, string.Empty);

        Assert.Equal(expectedExit, exitWithout);
        Assert.Equal(exitWithout, exitWith);
        // Nothing is normalised in the SARIF: it does not embed the output path.
        Assert.Equal(await File.ReadAllBytesAsync(sarifWithout, TestContext.Current.CancellationToken), await File.ReadAllBytesAsync(sarifWith, TestContext.Current.CancellationToken));
        // The console differs by the section and by the trailing `sarif: <path>` line (two paths): only that line is rewritten.
        string lastLine = $"sarif: {sarifWithout}{Environment.NewLine}";
        Assert.EndsWith(lastLine, consoleWithout, StringComparison.Ordinal);
        string expected = consoleWithout[..^lastLine.Length] + section + $"sarif: {sarifWith}{Environment.NewLine}";
        Assert.Equal(expected, consoleWith);
        Assert.Contains(section, consoleWith, StringComparison.Ordinal);
    }

    // The section is real: R-080/R-081/R-082 rows from a run with violations, plus the section of a run whose
    // rule inputs cannot be read (three "None." and the SYT-RUN tool problem).
    private string BuildRealSection()
    {
        _withRows.AddRiskySource("a.cs");
        _withRows.AddRiskySource("b.cs");
        _withRows.WriteCoverageReport();
        _withRows.WriteFacts();
        CancellationToken token = TestContext.Current.CancellationToken;
        string rows = _withRows.Render(token);
        string unreadable = _unreadable.Render(token);

        Assert.Contains("| src/A/a.cs |", rows, StringComparison.Ordinal);
        Assert.Contains("| src/A/b.cs |", rows, StringComparison.Ordinal);
        Assert.Contains("cyclomatic complexity 10", rows, StringComparison.Ordinal);
        Assert.Contains("- SYT-RUN: could not read full rule inputs: ", unreadable, StringComparison.Ordinal);
        string section = rows + unreadable;
        Assert.NotEmpty(section);
        return section;
    }

    private static (IReadOnlyList<Finding>, IReadOnlyList<ToolProblem>) RunResult(string run)
    {
        Finding error = new("SYT-0001", "error", "a finding", "src/A/a.cs", 1, 1, 1, 2, ["src/A/A.csproj"], ["net10.0"]);
        Finding note = error with { Level = "note" };
        return run switch
        {
            "clean" => ([], []),
            "note" => ([note], []),
            "error" => ([error], []),
            _ => ([], [new ToolProblem("SYT-RUN", "a tool problem")]),
        };
    }

    private async Task<(int ExitCode, string Console)> WriteAsync(
        IReadOnlyList<Finding> findings, IReadOnlyList<ToolProblem> problems, string sarifPath, string section)
    {
        TextWriter original = Console.Out;
        await using StringWriter captured = new();
        Console.SetOut(captured);
        try
        {
            int exitCode = CheckReportWriter.WriteFinalReport(
                "full", changeSet: null, fullReason: null, selectedRunProjects: [], findings, problems,
                nothingAffected: false, buildSeconds: 1.5, sarifPath, _out.Path, section);
            return (exitCode, captured.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
