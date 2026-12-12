using System.CommandLine;
using System.Text.Json;
using Sy11a.Docs.Cli;
using Sy11a.Gate;

namespace Sy11a.Docs.Tests;

/// <summary>
/// One run of the <c>sy11a-docs</c> command line in this process (no <c>dotnet run</c>): the exit code and what the run wrote to the console.
/// The console is process wide, so the classes that use this join the console collection.
/// </summary>
internal sealed record DocsRun(int ExitCode, string Output, string Error)
{
    private const string SarifPrefix = "sarif: ";

    /// <summary>
    /// The path on the last line of stdout, or null when the last line is not a <c>sarif:</c> line.
    /// </summary>
    public string? SarifPath
    {
        get
        {
            bool isPath = LastLine.StartsWith(SarifPrefix, StringComparison.Ordinal) && !LastLine.StartsWith("sarif: none (", StringComparison.Ordinal);
            return isPath ? LastLine[SarifPrefix.Length..] : null;
        }
    }

    /// <summary>
    /// The last line of stdout, without its line break.
    /// </summary>
    public string LastLine => Output.TrimEnd('\r', '\n').Split('\n')[^1].TrimEnd('\r');

    public static async Task<DocsRun> RunAsync(params string[] arguments)
    {
        using ConsoleCapture capture = new();
        InvocationConfiguration configuration = new() { EnableDefaultExceptionHandler = false };
        int exitCode = await CliRoot.Build().Parse(arguments).InvokeAsync(configuration, TestContext.Current.CancellationToken);
        return new DocsRun(exitCode, capture.Output, capture.Error);
    }

    /// <summary>
    /// Fails the test, with what the run printed, unless the run exited with <paramref name="expected"/>.
    /// </summary>
    public void AssertExit(int expected) => Assert.True(ExitCode == expected, Describe());

    /// <summary>
    /// The run exited two and its stderr holds every one of <paramref name="errorParts"/>.
    /// </summary>
    public void AssertFailed(params string[] errorParts)
    {
        AssertExit(2);
        Assert.All(errorParts, part => Assert.Contains(part, Error, StringComparison.Ordinal));
    }

    /// <summary>
    /// The run printed the Markdown report of a refusal and its SARIF reports status <c>error</c> with exactly the one notification.
    /// </summary>
    public void AssertErrorSarif(string notificationId)
    {
        Assert.StartsWith("sy11a-docs: could not check", Output, StringComparison.Ordinal);
        using JsonDocument sarif = ReadSarif();
        Assert.Equal("error", Properties(sarif).GetProperty("sy11a.status").GetString());
        Assert.Equal(2, Properties(sarif).GetProperty("sy11a.exitCode").GetInt32());
        Assert.Equal([notificationId], NotificationIds(sarif), StringComparer.Ordinal);
    }

    /// <summary>
    /// The run printed the Markdown report of its SY-GIT error and, on the last line of stdout, that it wrote no SARIF because the root of
    /// the repository is unknown (issue #702); no workspace refusal is involved.
    /// </summary>
    public void AssertNoSarifForAnUnknownRoot()
    {
        Assert.StartsWith("sy11a-docs: could not check", Output, StringComparison.Ordinal);
        Assert.Equal("sarif: none (the root of the repository is unknown)", LastLine);
        Assert.Null(SarifPath);
        Assert.DoesNotContain("SY-WORKSPACE", Error, StringComparison.Ordinal);
    }

    /// <summary>
    /// The SARIF path of the run, which is the default one under <c>artifacts/sy11a-docs</c>.
    /// </summary>
    public string DefaultSarifPath()
    {
        string path = Assert.IsType<string>(SarifPath);
        Assert.EndsWith(Path.Combine("artifacts", "sy11a-docs", "check.sarif"), path, StringComparison.Ordinal);
        return path;
    }

    /// <summary>
    /// A readable description of the run for an assertion message.
    /// </summary>
    public string Describe() => "exit " + ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + Environment.NewLine + "stdout:" + Environment.NewLine + Output + "stderr:" + Environment.NewLine + Error;

    /// <summary>
    /// The SARIF file of the run, parsed.
    /// </summary>
    public JsonDocument ReadSarif(string? path = null)
        => JsonDocument.Parse(File.ReadAllText(path ?? SarifPath ?? throw new InvalidOperationException("the run printed no sarif path: " + Describe())));

    /// <summary>
    /// The driver name of the single run of a SARIF document.
    /// </summary>
    public static string DriverName(JsonDocument sarif) => Run(sarif).GetProperty("tool").GetProperty("driver").GetProperty("name").GetString()!;

    /// <summary>
    /// The properties of the single invocation of a SARIF document (the <c>sy11a.*</c> keys).
    /// </summary>
    public static JsonElement Properties(JsonDocument sarif) => Run(sarif).GetProperty("invocations")[0].GetProperty("properties");

    /// <summary>
    /// The notifications of the single invocation of a SARIF document: the ids the tool reported as problems.
    /// </summary>
    public static IEnumerable<string> NotificationIds(JsonDocument sarif)
    {
        JsonElement invocation = Run(sarif).GetProperty("invocations")[0];
        return invocation.TryGetProperty("toolExecutionNotifications", out JsonElement notifications)
            ? notifications.EnumerateArray().Select(n => n.GetProperty("descriptor").GetProperty("id").GetString()!).ToList()
            : [];
    }

    /// <summary>
    /// The rules of the driver of a SARIF document.
    /// </summary>
    public static JsonElement Rules(JsonDocument sarif) => Run(sarif).GetProperty("tool").GetProperty("driver").GetProperty("rules");

    /// <summary>
    /// The rule of a SARIF driver as the report writes it: the title and the why/do/not of <paramref name="expected"/>, its entry in the table.
    /// </summary>
    public static void AssertRuleText(JsonElement rule, RuleInfo expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        JsonElement properties = rule.GetProperty("properties");
        Assert.Equal(expected.Id, rule.GetProperty("id").GetString());
        Assert.Equal(expected.Title, rule.GetProperty("shortDescription").GetProperty("text").GetString());
        Assert.Equal(expected.Why, properties.GetProperty("sy11a.why").GetString());
        Assert.Equal(expected.Do, properties.GetProperty("sy11a.do").GetString());
        Assert.Equal(expected.Not, properties.GetProperty("sy11a.not").GetString());
    }

    /// <summary>
    /// The results of the single run of a SARIF document.
    /// </summary>
    public static JsonElement Results(JsonDocument sarif) => Run(sarif).GetProperty("results");

    private static JsonElement Run(JsonDocument sarif) => sarif.RootElement.GetProperty("runs")[0];
}
