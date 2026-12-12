using System.Text.Json.Nodes;
using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

/// <summary>
/// A temporary profile workspace that sy11a-arch writes its error reports into, with readers for the single report it holds.
/// </summary>
internal sealed class ArchReportWorkspace : IDisposable
{
    private readonly TempDirectory _directory = new();

    public static WorkspaceTool Tool { get; } = new("sy11a-arch", "arch", 3);

    public string Path => _directory.Path;

    public string Reports => _directory.Combine("reports");

    public static WorkspaceErrorReport ErrorReport(string? reportTool = "sy11a-arch") => new(Tool, reportTool);

    /// <summary>
    /// Fails unless the report holds exactly one problem with this id and message.
    /// </summary>
    public static void AssertSingleProblem(JsonObject report, string id, string message)
    {
        JsonNode problem = SingleProblem(report);
        Assert.Equal(id, (string?)problem["id"]);
        Assert.Equal(message, (string?)problem["message"]);
    }

    public static JsonNode SingleProblem(JsonObject report) => Assert.Single(report["problems"]!.AsArray())!;

    public string Combine(params string[] parts) => _directory.Combine(parts);

    public string WriteFile(string name, string content) => _directory.WriteFile(name, content);

    /// <summary>
    /// The path of the one <c>*-arch.json</c> report under <c>reports</c>; fails when there is not exactly one.
    /// </summary>
    public string SingleReportPath() => Assert.Single(Directory.GetFiles(Reports, "*-arch.json"));

    public async Task<JsonObject> ReadSingleReportAsync()
        => JsonNode.Parse(await File.ReadAllTextAsync(SingleReportPath(), TestContext.Current.CancellationToken))!.AsObject();

    public void Dispose() => _directory.Dispose();
}
