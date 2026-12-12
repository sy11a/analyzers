using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sy11a.Gate;

// Reader for the package policy's `profile-options.json` (0006 step 4): the
// editorconfig keys a profile is allowed to set, the kebab-case `family`
// each key groups under, and the exact `values` a profile may pick. The
// file is a JSON array sorted by `key` (ordinal); `Parse` holds that
// contract by rejecting anything not strictly increasing, so both
// duplicates and disorder fail the parse instead of silently changing
// which entry a lookup finds. The `Values` list is a list of distinct
// non-empty strings (file order, not sorted), so `Allows` can answer a
// membership question in ordinal time without re-validating the input.
public sealed partial class ProfileOptions
{
    private const string EmbeddedResourceName = "Sy11a.Gate.profile-options.json";

    // The describe and the non-empty read of the file's entries, bound to
    // its noun.
    private static readonly PolicyEntries _entries = new("Profile options entry");

    // Parsed once, on first use, from the bytes embedded at build time;
    // the once-only guarantee (`ExecutionAndPublication`) is the helper's.
    private static readonly Lazy<ProfileOptions> _embedded = EmbeddedPolicyFile.Singleton(EmbeddedResourceName, static json => Parse(json));

    private static readonly string[] _requiredKeys = ["key", "family", "values", "reason"];

    // The required keys and no others may appear on an entry.
    private static readonly HashSet<string> _knownKeys =
    [
with(StringComparer.Ordinal),         "key", "family", "values", "reason",
    ];

    // Editorconfig prefixes the gate keeps for itself; a profile cannot
    // name any of them. `dotnet_diagnostic.<id>.severity` is the
    // per-rule severity line the guard parses directly, and
    // `dotnet_analyzer_diagnostic.<id>.severity` is the bulk / category
    // key (the guard refuses it on sight). `is_global` and
    // `global_level` are gate-owned. A list entry that starts with
    // any of these would shadow a guard rule, so the parse rejects
    // it here: the list can never hold a severity or bulk key, and
    // cannot shadow the gate's own keys.
    private static readonly string[] _forbiddenKeyPrefixes =
    [
        "dotnet_diagnostic.",
        "dotnet_analyzer_diagnostic.",
        "is_global",
        "global_level",
    ];

    private readonly Dictionary<string, ProfileOptionEntry> _byKey;

    private ProfileOptions(List<ProfileOptionEntry> entries)
    {
        Entries = entries;
        _byKey = new Dictionary<string, ProfileOptionEntry>(entries.Count, StringComparer.Ordinal);
        foreach (ProfileOptionEntry entry in entries)
        {
            // `Add` rather than the indexer: `Parse` has already rejected
            // duplicate keys via the strictly-increasing check, so a throw
            // here would mean that invariant was broken elsewhere.
            _byKey.Add(entry.Key, entry);
        }
    }

    // Every entry, in file order (the same ordinal order `Parse` enforces).
    public IReadOnlyList<ProfileOptionEntry> Entries { get; }

    // The policy file shipped inside this assembly (0006 step 4).
    public static ProfileOptions Embedded => _embedded.Value;

    public static ProfileOptions Parse(string json)
    {
        List<ProfileOptionEntry> entries = EmbeddedPolicyFile.ParseSortedEntries(
            json,
            "profile-options.json",
            "Profile options JSON root must be an array.",
            "keys",
            static (index, element) => ParseEntry(index, element),
            static entry => entry.Key,
            static (index, entry) => _entries.Describe(index, entry.Key));
        return new ProfileOptions(entries);
    }

    public bool TryGet(string key, [NotNullWhen(true)] out ProfileOptionEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _byKey.TryGetValue(key, out entry);
    }

    // The point of the profile-options file: tell a caller whether the
    // (key, value) pair a profile wants to set is one of the allowed
    // combinations. Both halves use ordinal comparison, mirroring the
    // ordering `Parse` enforces on the file itself.
    public bool Allows(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        if (!_byKey.TryGetValue(key, out ProfileOptionEntry? entry))
        {
            return false;
        }

        // `Values` is already a list of distinct non-empty strings (the
        // shape check in `ParseValues` guarantees both), so a linear scan
        // with `Ordinal` is the right cost for the typical two-or-three
        // element value lists and avoids a second dictionary just to
        // answer the question.
        foreach (string allowed in entry.Values)
        {
            if (string.Equals(allowed, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ProfileOptionEntry ParseEntry(int index, JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidDataException(_entries.Describe(index, key: null) + " must be a JSON object.");
        }

        _entries.RequireKnownKeysExactlyOnce(index, element, _knownKeys, _requiredKeys, "key");

        // `GetProperty` is safe: the shape check above rejected unknown
        // keys, duplicate keys and missing keys, so each of the four is
        // present exactly once. The key is read first so every later
        // error can name it; the shape and prefix checks reject keys
        // that would shadow a guard rule.
        string key = ParseKey(index, element.GetProperty("key"));
        string family = ParseFamily(index, key, element.GetProperty("family"));
        IReadOnlyList<string> values = ParseValues(index, key, element.GetProperty("values"));
        string reason = _entries.ReadNonEmptyString(index, key, "reason", element.GetProperty("reason"));

        return new ProfileOptionEntry(key, family, values, reason);
    }

    // An option key is editorconfig's own shape: lowercase, digits,
    // underscores and dots, with at least one character. The shape is
    // what the guard can produce on its own (every key it parses is in
    // that shape), so anything outside it would have to be carried by a
    // hand edit; rejecting it here keeps the list and the parser honest.
    [GeneratedRegex("^[a-z0-9_.]+$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex KeyName { get; }

    private static string ParseKey(int index, JsonElement value)
    {
        string key = _entries.ReadNonEmptyString(index, key: null, "key", value);
        if (!KeyName.IsMatch(key))
        {
            throw new InvalidDataException(_entries.Describe(index, key) + ": key 'key' must match [a-z0-9_.]+, but '" + key + "' is not.");
        }

        // Gate-owned prefixes: a list entry that starts with any of
        // them would shadow a guard rule (the severity prefixes) or the
        // keys the gate writes itself (`is_global`, `global_level`). The
        // check runs after the shape check, so an empty or otherwise
        // malformed key does not double-report.
        foreach (string prefix in _forbiddenKeyPrefixes)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException(_entries.Describe(index, key) + ": key 'key' must not start with '" + prefix + "'.");
            }
        }

        return key;
    }

    // A family name is kebab-case, the shape `variant` shares (the read is the
    // shared helper's, so is its refusal).
    private static string ParseFamily(int index, string key, JsonElement value)
        => _entries.ReadKebabCase(index, key, "family", value);

    private static IReadOnlyList<string> ParseValues(int index, string key, JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.Array)
        {
            throw new InvalidDataException(_entries.Describe(index, key) + ": key 'values' must be a non-empty array of non-empty distinct strings.");
        }

        int length = value.GetArrayLength();
        if (length is 0)
        {
            throw new InvalidDataException(_entries.Describe(index, key) + ": key 'values' must be a non-empty array of non-empty distinct strings.");
        }

        // Building a HashSet catches duplicates in one pass; the final
        // list is what callers iterate, and its order is the file order
        // because `ParseValues` is called once per entry.
        HashSet<string> seen = new(length, StringComparer.Ordinal);
        List<string> values = [with(length)];
        int valueIndex = 0;
        foreach (JsonElement element in value.EnumerateArray())
        {
            if (element.ValueKind is not JsonValueKind.String)
            {
                throw new InvalidDataException(_entries.Describe(index, key) + ": values[" + valueIndex.ToString(CultureInfo.InvariantCulture) + "] must be a non-empty string.");
            }

            string text = element.GetString()!;
            if (text.Length is 0)
            {
                throw new InvalidDataException(_entries.Describe(index, key) + ": values[" + valueIndex.ToString(CultureInfo.InvariantCulture) + "] must be a non-empty string.");
            }

            if (!seen.Add(text))
            {
                throw new InvalidDataException(_entries.Describe(index, key) + ": values[" + valueIndex.ToString(CultureInfo.InvariantCulture) + "] ('" + text + "') is a duplicate; values must be distinct.");
            }

            values.Add(text);
            valueIndex++;
        }

        return values;
    }
}