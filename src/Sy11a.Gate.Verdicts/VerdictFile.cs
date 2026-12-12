using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Sy11a.Gate.Verdicts;

// Reads and validates the operator's <ws>/verdicts.yaml (case 0006 R-080).
// The file is a single mapping whose only key is `verdicts` and whose value
// is a sequence of entries; every entry carries `rule`, `symbol`, `bodyHash`,
// `reason` and `approved`, all scalars, all non-empty after trimming, with
// `bodyHash` matching `^sha256:[0-9a-f]{64}$` (the full SHA-256 hex, all
// 64 lowercase digits — a 16-digit prefix is too short and expires a verdict
// on the first token change, which is what this entry is for), `symbol`
// matching `^<K>:\S+$` (a Roslyn documentation comment ID), and `approved`
// parsing as `yyyy-MM-dd`. No two entries share `rule` and `symbol`
// (ordinal), and no mapping repeats one of its keys. A YAML parse error is
// caught and rethrown as VerdictFileException naming the line.
public static partial class VerdictFile
{
    // sha256:0f3a9c41d2e87b650123456789abcdef0fedcba9876543210abcdef0123456789
    // (64 lowercase hex digits after the prefix).
    [GeneratedRegex("^sha256:[0-9a-f]{64}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex BodyHashPattern { get; }

    // <K>:\S+ (Roslyn documentation comment IDs use T:, M:, P:, E:, F: and N:).
    [GeneratedRegex("^[A-Z]:\\S+$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SymbolPattern { get; }

    public static IReadOnlyList<VerdictEntry> Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!File.Exists(path))
        {
            return [];
        }

        return Parse(File.ReadAllText(path), path);
    }

    // The profile-mode read of <ws>/verdicts.yaml shared by sy11a-lint and
    // sy11a-arch (case 0006 R-080; a missing file means no verdicts; #525).
    public static bool TryReadWorkspace(string workspaceFullPath, out IReadOnlyList<VerdictEntry> entries, out string? error)
    {
        ArgumentNullException.ThrowIfNull(workspaceFullPath);

        try
        {
            entries = Read(Path.Combine(workspaceFullPath, "verdicts.yaml"));
            error = null;
            return true;
        }
        catch (VerdictFileException ex)
        {
            entries = [];
            error = ex.Message;
            return false;
        }
    }

    public static IReadOnlyList<VerdictEntry> Parse(string text, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(sourceName);

        YamlStream stream = [];
        try
        {
            using StringReader reader = new(text);
            stream.Load(reader);
        }
        catch (YamlException exception)
        {
            throw new VerdictFileException(
                $"{sourceName}: not valid YAML at line {LineOf(exception.Start).ToString(CultureInfo.InvariantCulture)}: {exception.Message}",
                exception);
        }

        if (stream.Documents.Count is 0 || stream.Documents[0].RootNode is null)
        {
            return [];
        }

        if (stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new VerdictFileException($"{sourceName}: the root must be a mapping");
        }

        Dictionary<string, YamlNode> rootChildren = ReadUniqueMapping(root, sourceName, "the root mapping");
        if (!rootChildren.TryGetValue("verdicts", out YamlNode? verdictsNode))
        {
            throw new VerdictFileException($"{sourceName}: missing required key 'verdicts'");
        }

        if (rootChildren.Count is not 1)
        {
            string unknown = string.Join(", ", rootChildren.Keys.Where(static k => k is not "verdicts"));
            throw new VerdictFileException($"{sourceName}: unknown root key(s): {unknown}");
        }

        return ParseVerdictsSequence(sourceName, verdictsNode);
    }

    // Validates the `verdicts` value: a sequence, possibly empty. Each
    // child is one operator verdict, parsed with the same duplicate-key
    // rules as the root.
    private static IReadOnlyList<VerdictEntry> ParseVerdictsSequence(string sourceName, YamlNode verdictsNode)
    {
        if (verdictsNode is not YamlSequenceNode sequence)
        {
            throw new VerdictFileException($"{sourceName}: the 'verdicts' value must be a list");
        }

        if (sequence.Children.Count is 0)
        {
            return [];
        }

        List<VerdictEntry> entries = [];
        HashSet<(string Rule, string Symbol)> seen = [];
        for (int i = 0; i < sequence.Children.Count; i++)
        {
            YamlNode item = sequence.Children[i];
            int number = i + 1;
            if (item is not YamlMappingNode entry)
            {
                throw new VerdictFileException(
                    $"{sourceName}: entry {number.ToString(CultureInfo.InvariantCulture)}: must be a mapping");
            }

            Dictionary<string, YamlNode> fields = ReadUniqueMapping(entry, sourceName, $"entry {number.ToString(CultureInfo.InvariantCulture)}");
            VerdictEntry parsed = ParseEntry(sourceName, number, fields);

            if (!seen.Add((parsed.Rule, parsed.Symbol)))
            {
                throw new VerdictFileException(
                    $"{sourceName}: entry {number.ToString(CultureInfo.InvariantCulture)} ({parsed.Rule} {parsed.Symbol}): duplicate (rule, symbol) pair");
            }

            entries.Add(parsed);
        }

        return entries;
    }

    // Reads one mapping as a case-sensitive dictionary, rejecting
    // duplicate keys. `owner` prefixes the error message; entries say
    // "entry 3: duplicate key 'reason'".
    private static Dictionary<string, YamlNode> ReadUniqueMapping(YamlMappingNode mapping, string sourceName, string owner)
    {
        Dictionary<string, YamlNode> result = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
        {
            if (KeyOf(pair.Key) is not { } key)
            {
                throw new VerdictFileException(
                    $"{sourceName}: {owner}: mapping keys must be non-empty strings");
            }

            if (!result.TryAdd(key, pair.Value))
            {
                throw new VerdictFileException(
                    $"{sourceName}: {owner}: duplicate key '{key}'");
            }
        }

        return result;
    }

    // Validates one entry's five keys, returning a VerdictEntry or
    // throwing. Any other key is a VerdictFileException naming the
    // source, `entry <n>` and the offending key, e.g.
    // `verdicts.yaml: entry 1: unknown key 'note'`.
    // `approved` parses with DateOnly.TryParseExact so a non-ISO date
    // (e.g. 10/17/2026) is rejected.
    private static VerdictEntry ParseEntry(string sourceName, int number, Dictionary<string, YamlNode> fields)
    {
        foreach (string key in fields.Keys)
        {
            if (key is not ("rule" or "symbol" or "bodyHash" or "reason" or "approved"))
            {
                throw new VerdictFileException(
                    $"{sourceName}: entry {number.ToString(CultureInfo.InvariantCulture)}: unknown key '{key}'");
            }
        }

        string rule = RequireScalar(sourceName, number, "rule", fields);
        string symbol = RequireScalar(sourceName, number, "symbol", fields);
        string bodyHash = RequireScalar(sourceName, number, "bodyHash", fields);
        string reason = RequireScalar(sourceName, number, "reason", fields);
        string approvedRaw = RequireScalar(sourceName, number, "approved", fields);

        string prefix = $"{sourceName}: entry {number.ToString(CultureInfo.InvariantCulture)} ({rule} {symbol})";

        if (!BodyHashPattern.IsMatch(bodyHash))
        {
            throw new VerdictFileException($"{prefix}: 'bodyHash' must match 'sha256:' followed by 64 lowercase hex digits");
        }

        if (!SymbolPattern.IsMatch(symbol))
        {
            throw new VerdictFileException($"{prefix}: 'symbol' must be a documentation comment ID '<K>:' followed by a non-empty ID");
        }

        if (!DateOnly.TryParseExact(approvedRaw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly approved))
        {
            throw new VerdictFileException($"{prefix}: 'approved' must be a date in 'yyyy-MM-dd' format");
        }

        return new VerdictEntry(rule, symbol, bodyHash, reason, approved);
    }

    private static string RequireScalar(string sourceName, int number, string key, Dictionary<string, YamlNode> fields)
    {
        if (!fields.TryGetValue(key, out YamlNode? node))
        {
            throw new VerdictFileException(
                $"{sourceName}: entry {number.ToString(CultureInfo.InvariantCulture)}: missing required key '{key}'");
        }

        if (node is not YamlScalarNode scalar || scalar.Value is null)
        {
            throw new VerdictFileException(
                $"{sourceName}: entry {number.ToString(CultureInfo.InvariantCulture)}: '{key}' must be a string");
        }

        string value = scalar.Value.Trim();
        if (value.Length is 0)
        {
            throw new VerdictFileException(
                $"{sourceName}: entry {number.ToString(CultureInfo.InvariantCulture)}: '{key}' must be a non-empty string");
        }

        return value;
    }

    private static string? KeyOf(YamlNode node)
    {
        if (node is not YamlScalarNode scalar || scalar.Value is null)
        {
            return null;
        }

        string value = scalar.Value;
        return value.Length is 0 ? null : value;
    }

    private static int LineOf(Mark mark) => Math.Max(1, (int)mark.Line);
}