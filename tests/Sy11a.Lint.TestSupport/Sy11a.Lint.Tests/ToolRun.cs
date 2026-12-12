using System.Globalization;
using System.Text.Json.Nodes;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The outcome of one sy11a-lint process run.
/// </summary>
public sealed record ToolRun(string CommandLine, int ExitCode, string Stdout, string Stderr, string SarifPath, JsonNode? SarifNode)
{
    public JsonNode Sarif => SarifNode ?? throw new InvalidOperationException("SARIF not loaded.");

    public ToolRun With(string sarifPath, JsonNode sarif) => this with { SarifPath = sarifPath, SarifNode = sarif };

    // #600: a flaky failure is often only kept as the message's first line (sytest logs that line), so the first
    // line carries the actual exit code and the first problem the run reported, not only the expected code.
    public void AssertExit(int expected) =>
        Assert.True(ExitCode == expected, FirstLine(expected) + Environment.NewLine + Describe());

    public string FirstLine(int expected)
    {
        string first = string.Create(CultureInfo.InvariantCulture, $"expected exit code {expected}, got {ExitCode}");
        return FirstProblem() is { } problem ? first + ": " + problem : first + ".";
    }

    // The first tool-execution notification of the SARIF (`<id>: <text>`), else the first problem line (`SY-...: `) or
    // gate heading (`## SY-`) of the report on stdout, else the first non-empty stderr line; bounded to one line.
    public string? FirstProblem()
    {
        string? problem = FirstNotification() ?? FirstReportProblem(Stdout) ?? FirstNonEmptyLine(Stderr);
        if (problem is null)
        {
            return null;
        }

        string oneLine = problem.ReplaceLineEndings(" ").Trim();
        return oneLine.Length <= 300 ? oneLine : oneLine[..300] + "...";
    }

    // SarifNode is set by ToolHarness.LoadSarif; the tool writes exactly one run and invocation, but a partial node
    // must not turn a passing assertion's message into an exception.
    private string? FirstNotification()
    {
        if (SarifNode?["runs"] is not JsonArray { Count: > 0 } runs
            || runs[0]?["invocations"] is not JsonArray { Count: > 0 } invocations
            || invocations[0]?["toolExecutionNotifications"] is not JsonArray { Count: > 0 } notifications)
        {
            return null;
        }

        string? id = notifications[0]?["descriptor"]?["id"]?.ToString();
        string? text = notifications[0]?["message"]?["text"]?.ToString();
        return (id, text) switch
        {
            (null, null) => null,
            (null, _) => text,
            (_, null) => id,
            _ => id + ": " + text,
        };
    }

    // MarkdownReport prints tool problems as `SY-ID: message` lines and gate findings under headings that hold the
    // rule id as a code span (``## `SY-ID`: ...``, #754); the `## Report only` section is not a problem.
    private static string? FirstReportProblem(string stdout)
    {
        foreach (string line in Lines(stdout))
        {
            if (line.StartsWith("SY-", StringComparison.Ordinal) || line.StartsWith("## `SY-", StringComparison.Ordinal))
            {
                return line;
            }
        }

        return null;
    }

    public string Describe()
    {
        return string.Create(CultureInfo.InvariantCulture, $"command: {CommandLine}{Environment.NewLine}exit code: {ExitCode}{Environment.NewLine}")
            + $"--- stdout ---{Environment.NewLine}{Stdout}{Environment.NewLine}--- stderr ---{Environment.NewLine}{Stderr}";
    }

    private static string? FirstNonEmptyLine(string text) => Lines(text).FirstOrDefault(static line => line.Trim().Length > 0);

    private static IEnumerable<string> Lines(string text) => text.Split('\n').Select(static line => line.TrimEnd('\r'));
}
