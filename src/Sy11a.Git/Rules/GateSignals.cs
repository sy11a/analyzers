using System.Text.Json;

namespace Sy11a.Git.Rules;

// The reading of the files that carry the signals of a stricter gate
// (case 0010 R-052, spec C-6): the catalog of the rules, with its default
// and decision severities, and the globalconfigs that hold the severities.
//
// The readers are pure: they read a text and answer a question about it,
// and they never touch the repository. The rule reads each file at the base
// and at the head of the change and compares the two.
internal static class GateSignals
{
    // The key of the severity of one rule in a globalconfig:
    // `dotnet_diagnostic.CA1234.severity`.
    private const string RulePrefix = "dotnet_diagnostic.";

    // The key of the severity of a category of rules:
    // `dotnet_analyzer_diagnostic.category-Style.severity`.
    private const string CategoryPrefix = "dotnet_analyzer_diagnostic.category-";

    // The marker of a category of rules, as the key names it.
    private const string CategoryMarker = "category-";

    // The key of the severity of every rule of a globalconfig:
    // `dotnet_analyzer_diagnostic.severity`.
    private const string EveryRuleKey = "dotnet_analyzer_diagnostic.severity";

    // The tail every key of a severity ends in.
    private const string SeverityTail = ".severity";

    // The ranks of the severities (R-052): `none` < `silent` <
    // `suggestion` < `warning` < `error`. A severity the gate does not
    // know, and `default`, are no rank: the gate cannot tell whether
    // they are stricter than what came before, so the head skips them
    // and the base counts them as a key the base does not hold, and as
    // an exemption the head may lift.
    //
    // `refactoring` has the rank of `silent`: Roslyn reads the two
    // severities the same way, so the gate reads them the same way
    // too (#757).
    public const int NoneRank = 0;
    public const int SilentRank = 1;
    public const int SuggestionRank = 2;
    public const int WarningRank = 3;
    public const int ErrorRank = 4;

    // One rule of a catalog: its id, its default severity and the
    // severity of its decision.
    internal readonly record struct CatalogRule(string Id, string? DefaultSeverity, string? Decision);

    // One severity of a globalconfig: the key it belongs to and the
    // severity the file gives it.
    internal readonly record struct Severity(string Key, string Value);

    // The rules of the catalog, in the order of the file. The catalog
    // must be a JSON object with a `rules` array, and a rule without a
    // usable id is no rule. A default severity and a decision severity
    // that are missing or are no string are null.
    //
    // The reader throws a `JsonException` when the text is no JSON or has
    // no catalog shape: the rule turns that into the problem that ends
    // the run (R-011).
    public static IReadOnlyList<CatalogRule> CatalogRules(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        using JsonDocument document = JsonDocument.Parse(json);
        List<CatalogRule> catalog = [];
        if (document.RootElement.ValueKind is not JsonValueKind.Object
            || !document.RootElement.TryGetProperty("rules", out JsonElement rules)
            || rules.ValueKind is not JsonValueKind.Array)
        {
            throw new JsonException("the catalog must be an object with a rules array");
        }

        foreach (JsonElement rule in rules.EnumerateArray())
        {
            if (rule.ValueKind is not JsonValueKind.Object
                || !rule.TryGetProperty("id", out JsonElement id)
                || id.ValueKind is not JsonValueKind.String
                || id.GetString() is not { Length: > 0 } text)
            {
                continue;
            }

            string? defaultSeverity = null;
            if (rule.TryGetProperty("defaultSeverity", out JsonElement defaultValue)
                && defaultValue.ValueKind is JsonValueKind.String)
            {
                defaultSeverity = defaultValue.GetString();
            }

            string? decision = null;
            if (rule.TryGetProperty("decision", out JsonElement decisionValue)
                && decisionValue.ValueKind is JsonValueKind.Object
                && decisionValue.TryGetProperty("severity", out JsonElement severity)
                && severity.ValueKind is JsonValueKind.String)
            {
                decision = severity.GetString();
            }

            catalog.Add(new CatalogRule(text, defaultSeverity, decision));
        }

        return catalog;
    }

    // The severities a globalconfig sets, in the order of the file. A
    // line is read the way Roslyn reads a globalconfig: the separator
    // is the first `=` or `:`, whichever comes first, and the value
    // ends at the first `#` or `;`, the inline comment. A line that is
    // a comment and a line of another form are no severity, and a
    // later line for the same key wins: the key keeps the place of
    // its first line and the severity of its last. The keys are read
    // without regard to case, as Roslyn reads them.
    public static IReadOnlyList<Severity> Severities(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        List<Severity> severities = [];
        Dictionary<string, int> places = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length is 0 || trimmed[0] is '#' or ';')
            {
                continue;
            }

            int separator = SeparatorOf(trimmed);
            if (separator < 0)
            {
                continue;
            }

            string key = trimmed[..separator].Trim();
            if (!IsSeverityKey(key))
            {
                continue;
            }

            string value = ValueOf(trimmed[(separator + 1)..]);
            if (places.TryGetValue(key, out int place))
            {
                severities[place] = new Severity(key, value);
                continue;
            }

            places[key] = severities.Count;
            severities.Add(new Severity(key, value));
        }

        return severities;
    }

    // The severity the file gives every rule: the value of the key
    // `dotnet_analyzer_diagnostic.severity`, or null when the file
    // holds no such key. The key is read without regard to case, as
    // Roslyn reads it.
    //
    // A rule that holds no key of its own falls back to this severity,
    // and to the default of the analyzer when the file holds none
    // (#757).
    public static string? EveryRuleSeverity(IReadOnlyList<Severity> severities)
    {
        ArgumentNullException.ThrowIfNull(severities);

        foreach (Severity severity in severities)
        {
            if (string.Equals(severity.Key, EveryRuleKey, StringComparison.OrdinalIgnoreCase))
            {
                return severity.Value;
            }
        }

        return null;
    }

    // The rank of a severity (R-052), or null when the severity is no
    // rank: `default` and the values the gate does not know are no rank.
    // The rank does not depend on the case of the severity.
    //
    // `refactoring` has the rank of `silent`: Roslyn reads the two
    // severities the same way, so the gate reads them the same way
    // too (#757).
    public static int? Rank(string severity)
    {
        ArgumentNullException.ThrowIfNull(severity);

        return severity.ToLowerInvariant() switch
        {
            "none" => NoneRank,
            "silent" => SilentRank,
            "refactoring" => SilentRank,
            "suggestion" => SuggestionRank,
            "warning" => WarningRank,
            "error" => ErrorRank,
            _ => null,
        };
    }

    // The rank of a severity of the catalog (R-052, spec C-6), or null
    // when the severity is no rank: `default`, a missing severity and
    // the values the gate does not know are no rank. `hidden` has the
    // rank of `silent`, and `info` the rank of `suggestion`. The rank
    // does not depend on the case of the severity.
    //
    // `refactoring` has the rank of `silent` here too, as it has in
    // the ranks of a globalconfig (#757).
    public static int? CatalogRank(string? severity)
    {
        if (severity is null)
        {
            return null;
        }

        return severity.ToLowerInvariant() switch
        {
            "hidden" => SilentRank,
            "info" => SuggestionRank,
            _ => Rank(severity),
        };
    }

    // Whether the severity the head gives raises the one the base holds:
    // a base that holds no rank is raised when the head is at a warning
    // or above, as the gate cannot tell what came before; a base that
    // holds a rank is raised when the head rank is higher (R-052,
    // spec C-6).
    internal static bool IsRaise(int? baseRank, int headRank)
    {
        if (baseRank is null)
        {
            return headRank >= WarningRank;
        }

        return headRank > baseRank;
    }

    // The items of one list that another list does not hold: the base
    // paths the head names no more, the rule ids the base does not
    // hold. The comparison is ordinal, and the order of the items is
    // kept (#764, R-052).
    internal static List<string> Missing(IEnumerable<string> items, IEnumerable<string> known)
    {
        HashSet<string> held = new(known, StringComparer.Ordinal);
        List<string> missing = [];
        foreach (string item in items)
        {
            if (!held.Contains(item))
            {
                missing.Add(item);
            }
        }

        return missing;
    }

    // The name a key is known by in the message of a finding: the id of a
    // rule, the category of a group of rules, or the key itself.
    public static string NameOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (HasMiddle(key, RulePrefix))
        {
            return key[RulePrefix.Length..^SeverityTail.Length];
        }

        if (HasMiddle(key, CategoryPrefix))
        {
            return CategoryMarker + key[CategoryPrefix.Length..^SeverityTail.Length];
        }

        return key;
    }

    // Whether a key of a globalconfig holds a severity: the key of one
    // rule, the key of a category of rules, or the key of every rule.
    // The keys are read without regard to case, as Roslyn reads them.
    private static bool IsSeverityKey(string key)
    {
        if (string.Equals(key, EveryRuleKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return HasMiddle(key, RulePrefix) || HasMiddle(key, CategoryPrefix);
    }

    // Whether a key is a prefix, a middle of at least one character and
    // the tail of a severity. The case of the key does not matter.
    private static bool HasMiddle(string key, string prefix)
    {
        return key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && key.EndsWith(SeverityTail, StringComparison.OrdinalIgnoreCase)
            && key.Length > prefix.Length + SeverityTail.Length;
    }

    // The place of the separator of a line of a globalconfig: the first
    // `=` or `:`, whichever comes first, and -1 when the line holds
    // neither.
    private static int SeparatorOf(string line)
        => FirstOf(line.IndexOf('=', StringComparison.Ordinal), line.IndexOf(':', StringComparison.Ordinal));

    // The value of a line of a globalconfig: the text after the
    // separator, cut at the first `#` or `;`, the inline comment, and
    // trimmed.
    private static string ValueOf(string value)
    {
        int comment = FirstOf(value.IndexOf('#', StringComparison.Ordinal), value.IndexOf(';', StringComparison.Ordinal));
        return (comment < 0 ? value : value[..comment]).Trim();
    }

    // The first of two places, where -1 means the text holds no such
    // place.
    private static int FirstOf(int first, int second)
    {
        if (first < 0)
        {
            return second;
        }

        if (second < 0)
        {
            return first;
        }

        return Math.Min(first, second);
    }
}
