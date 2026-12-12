using System.Text.Json;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

internal static class SarifRuleCollector
{
    private static readonly JsonSerializerOptions _options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static HashSet<string> CollectRuleIds(IReadOnlyCollection<CompiledProject> projects)
    {
        HashSet<string> ids = [with(StringComparer.Ordinal)];
        foreach (CompiledProject project in projects)
        {
            if (!File.Exists(project.SarifPath))
            {
                continue;
            }

            SarifRoot? root;
            try
            {
                using FileStream stream = File.OpenRead(project.SarifPath);
                root = JsonSerializer.Deserialize<SarifRoot>(stream, _options);
            }
            catch (JsonException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            if (root?.Runs is null)
            {
                continue;
            }

            foreach (SarifRun run in root.Runs)
            {
                if (run.Results is null)
                {
                    continue;
                }

                foreach (SarifResult result in run.Results)
                {
                    if (result.Suppressions is { Count: > 0 })
                    {
                        continue;
                    }

                    string level = string.IsNullOrEmpty(result.Level) ? "warning" : result.Level;
                    if (level is not "error" and not "warning")
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(result.RuleId))
                    {
                        _ = ids.Add(result.RuleId);
                    }
                }
            }
        }
        return ids;
    }
}