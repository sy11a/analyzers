using System.Text.Json;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The results and the tool problems of the SARIF file <c>sy11a-arch check</c> wrote.
/// </summary>
public sealed record SarifReport(IReadOnlyList<SarifResult> Results, IReadOnlyList<string> ProblemIds)
{
    public static async Task<SarifReport> ReadAsync(string path, CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(path, cancellationToken));
        JsonElement run = document.RootElement.GetProperty("runs")[0];
        List<SarifResult> results = [];
        foreach (JsonElement result in run.GetProperty("results").EnumerateArray())
        {
            string? uri = null;
            int line = 0;
            if (result.TryGetProperty("locations", out JsonElement locations))
            {
                JsonElement physical = locations[0].GetProperty("physicalLocation");
                uri = physical.GetProperty("artifactLocation").GetProperty("uri").GetString();
                line = physical.TryGetProperty("region", out JsonElement region) ? region.GetProperty("startLine").GetInt32() : 0;
            }

            results.Add(new SarifResult(
                result.GetProperty("ruleId").GetString()!,
                uri,
                line,
                result.GetProperty("message").GetProperty("text").GetString()!));
        }

        List<string> problemIds = [];
        if (run.GetProperty("invocations")[0].TryGetProperty("toolExecutionNotifications", out JsonElement notifications))
        {
            problemIds.AddRange(notifications.EnumerateArray().Select(n => n.GetProperty("descriptor").GetProperty("id").GetString()!));
        }

        return new SarifReport(results, problemIds);
    }

    public IEnumerable<SarifResult> Of(string ruleId) => Results.Where(r => string.Equals(r.RuleId, ruleId, StringComparison.Ordinal));
}
