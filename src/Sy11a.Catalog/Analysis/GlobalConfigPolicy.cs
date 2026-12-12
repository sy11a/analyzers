using System.Globalization;
using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.Analysis;

internal static class GlobalConfigPolicy
{
    public const string ErrorSeverity = "error";
    public const string NoneSeverity = "none";

    public static IReadOnlyDictionary<string, Decision> Parse(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Global config not found at '{path}'.", path);
        }

        string[] lines = File.ReadAllLines(path);
        Dictionary<string, Decision> decisions = [with(StringComparer.Ordinal)];

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith('#', StringComparison.Ordinal) || trimmed.Length is 0)
            {
                continue;
            }

            string? id = ParseId(trimmed);
            if (id is null)
            {
                continue;
            }

            int equals = trimmed.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }
            string value = trimmed[(equals + 1)..].Trim();

            string severity = value.ToLowerInvariant();
            Decision decision = severity switch
            {
                ErrorSeverity => new Decision(ErrorSeverity, ReasonAbove(lines, i)),
                NoneSeverity => new Decision(NoneSeverity, ReasonAbove(lines, i)),
                _ => throw new InvalidOperationException(
                    string.Create(CultureInfo.InvariantCulture, $"Unsupported severity '{value}' for rule '{id}' in '{path}' (line {i + 1}).")
                    + " Only 'error' or 'none' are accepted (M2 decision 7)."),
            };
            decisions[id] = decision;
        }

        return decisions;
    }

    private static string? ReasonAbove(string[] lines, int currentLine)
    {
        if (currentLine <= 0)
        {
            return null;
        }
        string previous = lines[currentLine - 1].Trim();
        if (!previous.StartsWith('#', StringComparison.Ordinal))
        {
            return null;
        }
        return previous.TrimStart('#').Trim();
    }

    private static string? ParseId(string trimmed)
    {
        const string prefix = "dotnet_diagnostic.";
        if (!trimmed.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }
        string afterPrefix = trimmed[prefix.Length..];
        int dot = afterPrefix.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            return null;
        }
        string key = afterPrefix[..dot];
        string rest = afterPrefix[(dot + 1)..];
        if (!rest.StartsWith("severity", StringComparison.Ordinal))
        {
            return null;
        }
        return key;
    }
}