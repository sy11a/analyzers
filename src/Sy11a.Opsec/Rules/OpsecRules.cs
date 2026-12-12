using System.Text.Json;
using System.Text.RegularExpressions;
using Sy11a.Gate;

namespace Sy11a.Opsec.Rules;

// Reader of the gate's shipped shape file `policy/opsec-rules.json` (case 0013 R-020),
// modelled on the package policy readers of Sy11a.Gate: the file is embedded at build
// time, parsed once per run through the shared EmbeddedPolicyFile pipeline, and read
// strictly - an unknown schemaVersion, an unknown key, a duplicate id, an id that is not
// kebab-case (R-020, the schema's own pattern), an unknown rule, an empty field, a rule
// with no shape, a missing engagement id, a `hyphenJoinsWord` on an engagement shape,
// or a pattern that does not compile (every pattern is compiled with
// NonBacktracking | CultureInvariant, R-020) is an InvalidDataException
// the run answers with SYO-RULES (exit 2), never a run with a shape silently missing.
// No match timeout is passed: NonBacktracking is linear - a match cannot hang the run -
// which is the reading the analyzers agree to (the docs gate's instruction matcher makes
// it too).
internal sealed class OpsecRules
{
    private const string EmbeddedResourceName = "Sy11a.Opsec.opsec-rules.json";

    // The describe and the non-empty read of this file's shapes, bound to its noun.
    private static readonly PolicyEntries _entries = new("Opsec rules shape");

    // The two rules a shape may serve (R-020): the secret shapes and the engagement data.
    public const string SecretRuleId = "SYO0002";

    public const string EngagementRuleId = "SYO0003";

    // Parsed once, on first use, from the bytes embedded at build time.
    private static readonly Lazy<OpsecRules> _embedded =
        EmbeddedPolicyFile.Singleton(EmbeddedResourceName, static json => Parse(json));

    private static readonly string[] _requiredRootKeys = ["schemaVersion", "shapes"];

    private static readonly HashSet<string> _knownRootKeys =
    [
with(StringComparer.Ordinal),         "$schema", "schemaVersion", "shapes",
    ];

    private static readonly string[] _requiredShapeKeys = ["id", "rule", "kind", "pattern", "description"];

    // The one optional key of a shape: `hyphenJoinsWord` (R-021, amended 2026-11-17),
    // absent unless the file sets it - and a bound of the secret walk only: an SYO0003
    // shape that sets it is refused.
    private static readonly HashSet<string> _knownShapeKeys =
    [
with(StringComparer.Ordinal),         "id", "rule", "kind", "pattern", "description", "hyphenJoinsWord",
    ];

    // The three ids the engagement classifiers hold (R-022): a file that misses one turns
    // a kind off without a word, so the loader refuses it naming the id.
    private static readonly string[] _requiredEngagementIds = ["email-address", "ipv4-public", "ipv6-public"];

    private OpsecRules(List<OpsecShape> shapes) => Shapes = shapes;

    public IReadOnlyList<OpsecShape> Shapes { get; }

    // The shape file shipped inside this assembly (R-020).
    public static OpsecRules Embedded => _embedded.Value;

    public static OpsecRules Parse(string json)
    {
        return EmbeddedPolicyFile.Parse(
            json,
            "opsec-rules.json",
            JsonValueKind.Object,
            "Opsec rules JSON root must be an object.",
            static root => new OpsecRules(ReadShapes(root)));
    }

    // The shapes of one rule, in file order.
    public IReadOnlyList<OpsecShape> Of(string rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return [.. Shapes.Where(shape => string.Equals(shape.Rule, rule, StringComparison.Ordinal))];
    }

    private static List<OpsecShape> ReadShapes(JsonElement root)
    {
        RequireKnownKeysExactlyOnce("opsec-rules.json", root, _knownRootKeys, _requiredRootKeys);
        JsonElement version = root.GetProperty("schemaVersion");
        if (version.ValueKind is not JsonValueKind.Number || !version.TryGetInt32(out int schemaVersion) || schemaVersion is not 1)
        {
            throw new InvalidDataException("opsec-rules.json: key 'schemaVersion' must be 1; an unknown schemaVersion is refused.");
        }

        JsonElement shapes = root.GetProperty("shapes");
        if (shapes.ValueKind is not JsonValueKind.Array || shapes.GetArrayLength() is 0)
        {
            throw new InvalidDataException("opsec-rules.json: key 'shapes' must be a non-empty array.");
        }

        List<OpsecShape> read = [];
        HashSet<string> ids = [with(StringComparer.Ordinal)];
        bool secret = false;
        HashSet<string> engagementIds = [with(StringComparer.Ordinal)];
        int index = 0;
        foreach (JsonElement element in shapes.EnumerateArray())
        {
            OpsecShape shape = ReadShape(index, element);
            if (!ids.Add(shape.Id))
            {
                throw new InvalidDataException(_entries.Describe(index, shape.Id) + ": the id appears more than once.");
            }

            secret |= shape.Rule is SecretRuleId;
            if (shape.Rule is EngagementRuleId)
            {
                _ = engagementIds.Add(shape.Id);
            }

            read.Add(shape);
            index++;
        }

        // A rule of the table with no shape is a packaging error, and a fail-open one:
        // the rule would run and never fire, so the loader refuses the file instead.
        if (!secret)
        {
            throw new InvalidDataException("opsec-rules.json: no shape serves rule " + SecretRuleId + ".");
        }

        if (engagementIds.Count is 0)
        {
            throw new InvalidDataException("opsec-rules.json: no shape serves rule " + EngagementRuleId + ".");
        }

        // The classifiers of SYO0003 are three named shapes: a file that misses one is the
        // same fail-open packaging error, so it is refused the same way, naming the id.
        foreach (string requiredId in _requiredEngagementIds)
        {
            if (!engagementIds.Contains(requiredId))
            {
                throw new InvalidDataException("opsec-rules.json: no shape with the id '" + requiredId + "' serves rule " + EngagementRuleId + ".");
            }
        }

        return read;
    }

    private static OpsecShape ReadShape(int index, JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidDataException(_entries.Describe(index, key: null) + " must be a JSON object.");
        }

        RequireKnownKeysExactlyOnce(_entries.Describe(index, key: null), element, _knownShapeKeys, _requiredShapeKeys);
        string id = _entries.ReadKebabCase(index, key: null, "id", element.GetProperty("id"));
        string rule = _entries.ReadNonEmptyString(index, id, "rule", element.GetProperty("rule"));
        if (rule is not (SecretRuleId or EngagementRuleId))
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": key 'rule' must be '" + SecretRuleId + "' or '" + EngagementRuleId + "'.");
        }

        string kind = _entries.ReadNonEmptyString(index, id, "kind", element.GetProperty("kind"));
        string pattern = _entries.ReadNonEmptyString(index, id, "pattern", element.GetProperty("pattern"));
        string description = _entries.ReadNonEmptyString(index, id, "description", element.GetProperty("description"));
        bool hyphenJoinsWord = ReadHyphenJoinsWord(index, id, rule, element);
        try
        {
            // Compiled here or the file is refused (R-020: a pattern that does not compile
            // is never a runtime skip). No timeout: NonBacktracking is linear.
            return new OpsecShape(
                id,
                rule,
                kind,
                new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant),
                description,
                hyphenJoinsWord);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": the pattern does not compile (NonBacktracking, CultureInvariant): " + ex.Message, ex);
        }
    }

    // The read of the optional `hyphenJoinsWord` flag (R-021, amended 2026-11-17): an
    // absent flag reads false, and anything but a boolean refuses the file, the same
    // strictness every other field of a shape is read with. The flag is a bound of the
    // secret walk, so a shape of the engagement rule that sets it is refused too: a key
    // that would mean nothing is never silently ignored.
    private static bool ReadHyphenJoinsWord(int index, string id, string rule, JsonElement element)
    {
        if (!element.TryGetProperty("hyphenJoinsWord", out JsonElement flag))
        {
            return false;
        }

        if (rule is EngagementRuleId)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": key 'hyphenJoinsWord' serves " + SecretRuleId + " only - an " + EngagementRuleId + " shape that sets it is refused.");
        }

        if (flag.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            throw new InvalidDataException(_entries.Describe(index, id) + ": key 'hyphenJoinsWord' must be a boolean.");
        }

        return flag.ValueKind is JsonValueKind.True;
    }

    // One pass over an object's keys: each key must be known and appear exactly once, and
    // every required key must be present - the same shape check the rule-kinds reader
    // makes, so a hand edit that adds, repeats or drops a key is a refusal, not a value
    // the reader silently ignores. `where` names what is being read - the file for the
    // root, the shape's index and id for a shape.
    private static void RequireKnownKeysExactlyOnce(string where, JsonElement element, HashSet<string> known, string[] required)
    {
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!known.Contains(property.Name))
            {
                throw new InvalidDataException(where + ": unknown key '" + property.Name + "'.");
            }

            if (!seen.Add(property.Name))
            {
                throw new InvalidDataException(where + ": key '" + property.Name + "' appears more than once.");
            }
        }

        foreach (string key in required)
        {
            if (!seen.Contains(key))
            {
                throw new InvalidDataException(where + ": key '" + key + "' is missing.");
            }
        }
    }
}
