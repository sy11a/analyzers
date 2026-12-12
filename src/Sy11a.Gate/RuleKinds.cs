using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sy11a.Gate;

// Reader for the package policy's `rule-kinds.json` (0006 R-043): the
// role (`kind`) and consequence (`effect`) of every rule id, plus the
// house `variant` a rule belongs to. The file is a JSON array sorted by
// id (ordinal); `Parse` holds that contract by rejecting anything not
// strictly increasing, so both duplicates and disorder fail the parse
// instead of silently changing which entry a lookup finds.
public sealed partial class RuleKinds
{
    private const string EmbeddedResourceName = "Sy11a.Gate.rule-kinds.json";

    // The describe and the non-empty read of the file's entries, bound to
    // its noun.
    private static readonly PolicyEntries _entries = new("Rule kinds entry");

    // Parsed once, on first use, from the bytes embedded at build time;
    // the once-only guarantee (`ExecutionAndPublication`) is the helper's.
    private static readonly Lazy<RuleKinds> _embedded = EmbeddedPolicyFile.Singleton(EmbeddedResourceName, static json => Parse(json));

    private static readonly string[] _requiredKeys = ["id", "kind", "effect", "variant", "reason"];

    // The required keys and the optional ones (`reports`, `noCounter`, `minCSharp`).
    private static readonly HashSet<string> _knownKeys =
    [
with(StringComparer.Ordinal),         "id", "kind", "effect", "variant", "reason", "reports", "noCounter", "minCSharp",
    ];

    private readonly Dictionary<string, RuleKindEntry> _byId;

    private readonly Dictionary<(string Family, string Variant), List<string>> _reporting = [];

    private RuleKinds(List<RuleKindEntry> entries)
    {
        Entries = entries;
        _byId = new Dictionary<string, RuleKindEntry>(entries.Count, StringComparer.Ordinal);
        foreach (RuleKindEntry entry in entries)
        {
            // `Add` rather than the indexer: `Parse` has already rejected
            // duplicate ids via the strictly-increasing check, so a throw
            // here would mean that invariant was broken elsewhere.
            _byId.Add(entry.Id, entry);
            IndexReporting(entry);
        }
    }

    // Every entry, in file order (the same ordinal order `Parse` enforces).
    public IReadOnlyList<RuleKindEntry> Entries { get; }

    // The policy file shipped inside this assembly (0006 R-043).
    public static RuleKinds Embedded => _embedded.Value;

    public static RuleKinds Parse(string json)
    {
        return EmbeddedPolicyFile.Parse(
            json,
            "rule-kinds.json",
            JsonValueKind.Array,
            "Rule kinds JSON root must be an array.",
            static root => new RuleKinds(EmbeddedPolicyFile.ReadSortedEntries(
                root,
                static (index, element) => ParseEntry(index, element),
                static entry => entry.Id,
                "ids",
                static (index, entry) => _entries.Describe(index, entry.Id))));
    }

    public bool TryGet(string id, [NotNullWhen(true)] out RuleKindEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _byId.TryGetValue(id, out entry);
    }

    // The ids of the rules of `family` that can report a site of `variant`,
    // in file (ordinal) order. Empty when no rule of the family names the
    // variant in its `reports`: the caller then has no single rule to name.
    public IReadOnlyList<string> RulesReporting(string family, string variant)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(variant);
        return _reporting.TryGetValue((family, variant), out List<string>? ids) ? ids : [];
    }

    private void IndexReporting(RuleKindEntry entry)
    {
        if (entry.Variant is null || entry.Reports is null)
        {
            return;
        }

        foreach (string variant in entry.Reports)
        {
            if (!_reporting.TryGetValue((entry.Variant, variant), out List<string>? ids))
            {
                ids = [];
                _reporting.Add((entry.Variant, variant), ids);
            }

            ids.Add(entry.Id);
        }
    }

    private static RuleKindEntry ParseEntry(int index, JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidDataException(_entries.Describe(index, key: null) + " must be a JSON object.");
        }

        _entries.RequireKnownKeysExactlyOnce(index, element, _knownKeys, _requiredKeys, "id");

        // `GetProperty` is safe: the shape check above rejected unknown
        // keys, duplicate keys and missing keys, so each of the five is
        // present exactly once. The id is read first so every later
        // error can name it.
        string id = _entries.ReadNonEmptyString(index, key: null, "id", element.GetProperty("id"));
        RuleKind kind = ParseKind(index, id, element.GetProperty("kind"));
        RuleEffect effect = ParseEffect(index, id, element.GetProperty("effect"));
        string? variant = ParseVariant(index, id, element.GetProperty("variant"));
        string reason = _entries.ReadNonEmptyString(index, id, "reason", element.GetProperty("reason"));

        // A consistency rule exists to keep every repository warning-clean
        // in the same places; a blocking one would turn a style
        // disagreement into a broken build, so the file may not ship one.
        if (kind is RuleKind.Consistency && effect is RuleEffect.Block)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": a 'consistency' rule cannot have effect 'block' (consistency rules always warn).");
        }

        IReadOnlyList<string>? reports = ParseReports(index, id, variant, element);
        string? noCounter = ParseNoCounter(index, id, variant, element);
        decimal? minCSharp = ParseMinCSharp(index, id, element);
        return new RuleKindEntry(id, kind, effect, variant, reason, reports, noCounter, minCSharp);
    }

    // `reports` is optional: the variants of the rule's family whose sites the
    // rule can report, as a non-empty array of distinct kebab-case names. A
    // rule with no family has no variants to report.
    private static IReadOnlyList<string>? ParseReports(int index, string id, string? variant, JsonElement element)
    {
        if (!element.TryGetProperty("reports", out JsonElement value))
        {
            return null;
        }

        if (variant is null)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": key 'reports' needs a 'variant' family to report its variants.");
        }

        if (value.ValueKind is not JsonValueKind.Array || value.GetArrayLength() is 0)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": key 'reports' must be a non-empty array of distinct kebab-case strings.");
        }

        List<string> reports = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            string name = _entries.ReadNonEmptyString(index, id, "reports", item);
            if (!VariantName.IsMatch(name) || reports.Contains(name, StringComparer.Ordinal))
            {
                throw new InvalidDataException(_entries.Describe(index, id) + ": key 'reports' must be a non-empty array of distinct kebab-case strings, but '" + name + "' is not.");
            }

            reports.Add(name);
        }

        return reports;
    }

    // `noCounter` is optional: why a rule that names a house variant has no
    // variant counter (#503, D-11). One line of plain text; a rule with a
    // `variant` family has a counter and needs no reason.
    private static string? ParseNoCounter(int index, string id, string? variant, JsonElement element)
    {
        if (!element.TryGetProperty("noCounter", out JsonElement value))
        {
            return null;
        }

        if (variant is not null)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": key 'noCounter' is for a rule with no 'variant' family; this one has a counter.");
        }

        string reason = _entries.ReadNonEmptyString(index, id, "noCounter", value);
        foreach (char c in reason)
        {
            UnicodeCategory category = char.GetUnicodeCategory(c);
            if (char.IsControl(c) || category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                throw new InvalidDataException(_entries.Describe(index, id) + ": key 'noCounter' must be one line of plain text.");
            }
        }

        return reason;
    }

    // `minCSharp` is optional: the lowest C# language version the rule applies
    // to, a positive JSON number such as 10 or 7.3 (#504, D-12).
    private static decimal? ParseMinCSharp(int index, string id, JsonElement element)
    {
        if (!element.TryGetProperty("minCSharp", out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind is not JsonValueKind.Number || !value.TryGetDecimal(out decimal version) || version <= 0)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": key 'minCSharp' must be a positive number such as 10 or 7.3.");
        }

        return version;
    }

    // `kind` and `effect` are both one word of two: the word read, and the two
    // words the file may spell, refused with both named.
    private static T ParseChoice<T>(int index, string? id, string field, JsonElement value, (string Word, T Value) first, (string Word, T Value) second)
        where T : struct, Enum
    {
        string? text = value.ValueKind is JsonValueKind.String ? value.GetString() : null;
        if (string.Equals(text, first.Word, StringComparison.Ordinal))
        {
            return first.Value;
        }

        if (string.Equals(text, second.Word, StringComparison.Ordinal))
        {
            return second.Value;
        }

        throw new InvalidDataException(_entries.Describe(index, id) + ": key '" + field + "' must be '" + first.Word + "' or '" + second.Word + "'.");
    }

    private static RuleKind ParseKind(int index, string? id, JsonElement value)
        => ParseChoice(index, id, "kind", value, ("consistency", RuleKind.Consistency), ("quality", RuleKind.Quality));

    private static RuleEffect ParseEffect(int index, string? id, JsonElement value)
        => ParseChoice(index, id, "effect", value, ("block", RuleEffect.Block), ("warn", RuleEffect.Warn));

    // A variant name is kebab-case (plan item 1); the pattern is source
    // generated and carries a timeout, as the regex analyzers require.
    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex VariantName { get; }

    private static string? ParseVariant(int index, string? id, JsonElement value)
    {
        // `null` means the rule belongs to no house variant; any other
        // spelling of "nothing" (empty string, non-string literals) is a
        // file error, so callers can rely on null-or-real-name.
        if (value.ValueKind is JsonValueKind.Null)
        {
            return null;
        }

        return _entries.ReadKebabCase(index, id, "variant", value);
    }
}
