using System.Globalization;
using System.Text.Json;

namespace Sy11a.Gate;

// The header of a 0006 step 4 profile: the schema version the file was
// produced against (currently `1`) and the `policyVersion` of the
// Sy11a.Analyzers package the profile is bound to. `Parse` is the only
// way to build a manifest whose values are valid: a positional record's
// constructor is public, so a caller could otherwise fabricate a header
// the policy does not ship.
public sealed record ProfileManifest(int SchemaVersion, string PolicyVersion)
{
    // The single schema version this reader understands (0006 step 4).
    // A profile whose schemaVersion differs must be regenerated; a
    // future gate that ships a new schema can bump the constant and the
    // refusal, and every old profile is rejected by shape alone.
    private const int SupportedSchemaVersion = 1;

    private static readonly string[] _requiredKeys = ["schemaVersion", "policyVersion"];

    public static ProfileManifest Parse(string json)
    {
        return EmbeddedPolicyFile.Parse(
            json,
            "profile manifest",
            JsonValueKind.Object,
            "Profile manifest JSON root must be an object.",
            static root =>
            {
                (int schemaVersion, string policyVersion) = ReadFields(root);

                // `schemaVersion` is `1`; any other number (including a non-integer
                // like `1.0` or a string spelling) is rejected here, not in
                // `ReadSchemaVersion`, so the constant above stays the single source
                // of truth for what is accepted.
                if (schemaVersion is not SupportedSchemaVersion)
                {
                    throw new InvalidDataException("Profile manifest: schemaVersion must be " + SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture) + ", but was " + schemaVersion.ToString(CultureInfo.InvariantCulture) + ".");
                }

                return new ProfileManifest(schemaVersion, policyVersion);
            });
    }

    // One pass over the object's keys: each of the two must appear
    // exactly once and nothing else may. Checking the shape before
    // reading any value is what lets the post-pass validation find
    // missing keys without `KeyNotFoundException` surprises.
    private static (int SchemaVersion, string PolicyVersion) ReadFields(JsonElement root)
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        int? schemaVersion = null;
        string? policyVersion = null;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case "schemaVersion":
                case "policyVersion":
                    {
                        // A repeated key means a hand edit left two values
                        // that disagree; refusing beats letting the last win.
                        if (!seen.Add(property.Name))
                        {
                            throw new InvalidDataException("Profile manifest: key '" + property.Name + "' appears more than once.");
                        }

                        if (property.NameEquals("schemaVersion"))
                        {
                            schemaVersion = ReadSchemaVersion(property.Value);
                        }
                        else
                        {
                            policyVersion = ReadPolicyVersion(property.Value);
                        }

                        break;
                    }
                default:
                    throw new InvalidDataException("Profile manifest: unknown key '" + property.Name + "'.");
            }
        }

        // Presence: the pass above rejects unknowns and duplicates, so a
        // key that is not in `seen` never appeared; without this check a
        // missing key would surface later as `KeyNotFoundException`.
        foreach (string required in _requiredKeys)
        {
            if (!seen.Contains(required))
            {
                throw new InvalidDataException("Profile manifest: key '" + required + "' is missing.");
            }
        }

        return (schemaVersion!.Value, policyVersion!);
    }

    private static int ReadSchemaVersion(JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.Number)
        {
            throw new InvalidDataException("Profile manifest: key 'schemaVersion' must be the number " + SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture) + ".");
        }

        // `TryGetInt32` refuses non-integer numbers (1.0 fails) and
        // values outside the int range; either is a malformed manifest.
        if (!value.TryGetInt32(out int parsed))
        {
            throw new InvalidDataException("Profile manifest: key 'schemaVersion' must be the integer " + SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture) + ", but was a non-integer or out-of-range number.");
        }

        return parsed;
    }

    private static string ReadPolicyVersion(JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.String)
        {
            throw new InvalidDataException("Profile manifest: key 'policyVersion' must be a string 'x.y.z' of three non-negative integers.");
        }

        string text = value.GetString()!;
        if (text.Length is 0)
        {
            throw new InvalidDataException("Profile manifest: key 'policyVersion' must be a string 'x.y.z' of three non-negative integers.");
        }

        // The full semantic-version pre-release / build-metadata form
        // (e.g. `0.26.0-beta.1+sha.deadbeef`) is not a profile header;
        // the policy version is the three-integer form, no prefix or
        // suffix. Stripping any `-suffix` or `+metadata` would be
        // permissive in a way that hides a misuse, so the literal match
        // is required instead.
        string[] parts = text.Split('.');
        if (parts.Length is not 3)
        {
            throw new InvalidDataException("Profile manifest: key 'policyVersion' must be a string 'x.y.z' of three non-negative integers, but '" + text + "' has " + parts.Length.ToString(CultureInfo.InvariantCulture) + " part(s).");
        }

        // `int.TryParse` with `NumberStyles.None` accepts digits and
        // nothing else (no sign, no whitespace, no thousands), which is
        // exactly the shape the policy uses. A leading zero on a part
        // with more than one digit (`026` or `00`) is rejected: a
        // leading zero is a hand edit that has no semantic version in
        // the wild, and allowing it would let a profile obscure its
        // version. The single digit `0` is fine.
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length is 0
                || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int segment)
                || segment < 0
                || (part.Length > 1 && part[0] == '0'))
            {
                throw new InvalidDataException("Profile manifest: key 'policyVersion' must be a string 'x.y.z' of three non-negative integers, but '" + text + "' is not.");
            }
        }

        return text;
    }
}