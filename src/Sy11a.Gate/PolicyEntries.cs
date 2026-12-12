using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sy11a.Gate;

// The per-reader binding of the policy-file pipeline's entry helpers: the noun an
// error names the file's entries by ("Rule kinds entry", "Profile options entry",
// "Opsec rules shape"), the describe that places an error on one entry, the read
// of a field that must be a non-empty string, and the shape checks a policy
// object's keys hold to. One instance per reader, held as a private static field
// of the reader, so the wording and the checks stay one place instead of one copy
// per reader.
internal sealed partial class PolicyEntries(string what)
{
    // Places an error on one entry: the noun, the entry's ordinal index, and its id
    // or key when that itself parsed - a file that is hand-edited needs errors that
    // can be located.
    public string Describe(int index, string? key)
    {
        // Invariant for the index: parse errors surface on machines with arbitrary
        // locales and must stay greppable across them.
        return what + " " + index.ToString(CultureInfo.InvariantCulture)
            + (key is null ? string.Empty : " ('" + key + "')");
    }

    // The read of a policy field that must be a non-empty string, refused as an
    // `InvalidDataException` on the entry, like every parse refusal of the pipeline.
    public string ReadNonEmptyString(int index, string? key, string field, JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.String)
        {
            throw new InvalidDataException(Describe(index, key) + ": key '" + field + "' must be a non-empty string.");
        }

        // `GetString` on a `String`-kind element is never null; the `!` only
        // satisfies the compiler.
        string text = value.GetString()!;
        if (text.Length is 0)
        {
            throw new InvalidDataException(Describe(index, key) + ": key '" + field + "' must be a non-empty string.");
        }

        return text;
    }

    // A kebab-case name (`variant`, `family`): the read of a non-empty string whose
    // value must be `[a-z0-9]+(-[a-z0-9]+)*` - the shape both name keys of the
    // package policy share. The pattern is source generated and carries a timeout,
    // as the regex analyzers require.
    public string ReadKebabCase(int index, string? key, string field, JsonElement value)
    {
        string text = ReadNonEmptyString(index, key, field, value);
        if (!KebabName.IsMatch(text))
        {
            throw new InvalidDataException(Describe(index, key) + ": key '" + field + "' must be kebab-case ([a-z0-9]+(-[a-z0-9]+)*), but '" + text + "' is not.");
        }

        return text;
    }

    // One pass over a policy object's keys: each key must be one of `knownKeys`,
    // no key may appear twice, and every key of `requiredKeys` must be present -
    // the shape check that lets a reader then use plain `GetProperty` calls that
    // cannot throw. The entry's name key is captured as the pass goes, so an error
    // further into the object can still name the entry; a repeated name key means
    // a hand edit left two values that disagree, and refusing beats letting the
    // last win.
    public void RequireKnownKeysExactlyOnce(int index, JsonElement element, HashSet<string> knownKeys, string[] requiredKeys, string nameKey)
    {
        string? name = null;
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!knownKeys.Contains(property.Name))
            {
                throw new InvalidDataException(Describe(index, name) + ": unknown key '" + property.Name + "'.");
            }

            if (property.NameEquals(nameKey) && property.Value.ValueKind is JsonValueKind.String)
            {
                name = property.Value.GetString();
            }

            if (!seen.Add(property.Name))
            {
                throw new InvalidDataException(Describe(index, name) + ": key '" + property.Name + "' appears more than once.");
            }
        }

        // Presence: the pass above rejects unknowns and duplicates, so a key that
        // is not in `seen` never appeared; without this check a missing key would
        // surface later as `KeyNotFoundException`.
        foreach (string required in requiredKeys)
        {
            if (!seen.Contains(required))
            {
                throw new InvalidDataException(Describe(index, name) + ": key '" + required + "' is missing.");
            }
        }
    }

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex KebabName { get; }
}
