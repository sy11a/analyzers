using System.Text.Json;

namespace Sy11a.Test.Tests;

// The one tool problem of a `check` SARIF report (toolExecutionNotifications), with the run's mode: shared by the rows that
// read a report's single problem (#1369 S4-1b, one copy instead of one per class, SYA1201).
internal static class SarifToolProblem
{
    public static (string Id, string Message, string Mode) Of(string sarifPath)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(sarifPath));
        JsonElement invocation = document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0];
        JsonElement notification = Assert.Single(invocation.GetProperty("toolExecutionNotifications").EnumerateArray().ToList());
        return (
            notification.GetProperty("descriptor").GetProperty("id").GetString()!,
            notification.GetProperty("message").GetProperty("text").GetString()!,
            invocation.GetProperty("properties").GetProperty("sy11a.mode").GetString()!);
    }
}
