using System.Text.RegularExpressions;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The strict reader of the shipped shape file (case 0013 R-020): the embedded file loads with one shape per family, every
/// pattern compiled NonBacktracking and CultureInvariant, and every hand edit the reader refuses is an
/// <see cref="InvalidDataException"/> that names the place - the run answers it with SYO-RULES, exit 2.
/// </summary>
public sealed class OpsecRulesTests
{
    private const string Secret = """{"id":"a-secret","rule":"SYO0002","kind":"a secret","pattern":"qq[0-9]{3}","description":"d"}""";

    private const string Email = """{"id":"email-address","rule":"SYO0003","kind":"an email","pattern":"[a-z]+@[a-z.]+","description":"d"}""";

    private const string Ipv4 = """{"id":"ipv4-public","rule":"SYO0003","kind":"an address","pattern":"[0-9]+","description":"d"}""";

    private const string Ipv6 = """{"id":"ipv6-public","rule":"SYO0003","kind":"a v6 address","pattern":"[0-9a-f:]+:[0-9a-f:]+","description":"d"}""";

    // The three engagement shapes a valid file must hold (m6 of the review of #1300/#1305: the reader requires every
    // engagement id), joined the way Doc joins shapes.
    internal const string Address = Email + "," + Ipv4 + "," + Ipv6;

    // A shape file of the given shapes, written the way the shipped one is.
    internal static string Doc(params string[] shapes) => "{\"schemaVersion\":1,\"shapes\":[" + string.Join(',', shapes) + "]}";

    // One shape with one key replaced (or dropped, when the value is null) - the rest a valid SYO0002 shape.
    private static string ShapeWith(string key, string? json)
    {
        Dictionary<string, string> keys = new(StringComparer.Ordinal)
        {
            ["id"] = "\"a-secret\"",
            ["rule"] = "\"SYO0002\"",
            ["kind"] = "\"a secret\"",
            ["pattern"] = "\"qq[0-9]{3}\"",
            ["description"] = "\"d\"",
        };
        if (json is null)
        {
            _ = keys.Remove(key);
        }
        else
        {
            keys[key] = json;
        }

        return "{" + string.Join(',', keys.Select(static pair => "\"" + pair.Key + "\":" + pair.Value)) + "}";
    }

    public static TheoryData<string, string> Refusals()
    {
        return new()
        {
            { "{\"schemaVersion\":2,\"shapes\":[" + Secret + "," + Address + "]}", "opsec-rules.json: key 'schemaVersion' must be 1" },
            { "{\"schemaVersion\":\"1\",\"shapes\":[" + Secret + "," + Address + "]}", "key 'schemaVersion' must be 1" },
            { "{\"schemaVersion\":1.5,\"shapes\":[" + Secret + "," + Address + "]}", "key 'schemaVersion' must be 1" },
            { "{\"shapes\":[" + Secret + "," + Address + "]}", "opsec-rules.json: key 'schemaVersion' is missing" },
            { "{\"schemaVersion\":1}", "opsec-rules.json: key 'shapes' is missing" },
            { "{\"schemaVersion\":1,\"shapes\":[],\"extra\":true}", "opsec-rules.json: unknown key 'extra'" },
            { "{\"schemaVersion\":1,\"schemaVersion\":1,\"shapes\":[" + Secret + "," + Address + "]}", "opsec-rules.json: key 'schemaVersion' appears more than once" },
            { "{\"schemaVersion\":1,\"shapes\":[]}", "key 'shapes' must be a non-empty array" },
            { "{\"schemaVersion\":1,\"shapes\":{}}", "key 'shapes' must be a non-empty array" },
            { "[]", "Opsec rules JSON root must be an object." },
            { "{\"schemaVersion\":1,", "opsec-rules.json is not valid JSON" },
            { Doc("42", Address), "Opsec rules shape 0 must be a JSON object" },
            { Doc(Secret.Replace("\"kind\"", "\"kind\":\"twice\",\"kind\"", StringComparison.Ordinal), Address), "Opsec rules shape 0: key 'kind' appears more than once" },
            { Doc(Secret, Address, Secret), "Opsec rules shape 4 ('a-secret'): the id appears more than once" },
            { Doc(Secret), "opsec-rules.json: no shape serves rule SYO0003." },
            { Doc(Address), "opsec-rules.json: no shape serves rule SYO0002." },
        };
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_hand_edit_the_reader_refuses_is_an_InvalidDataException_naming_the_place(string json, string expected)
    {
        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => OpsecRules.Parse(json));

        Assert.Contains(expected, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("note", "\"x\"", "Opsec rules shape 0: unknown key 'note'")]
    [InlineData("description", null, "Opsec rules shape 0: key 'description' is missing")]
    [InlineData("id", "\"\"", "Opsec rules shape 0: key 'id' must be a non-empty string")]
    [InlineData("id", "7", "Opsec rules shape 0: key 'id' must be a non-empty string")]
    // An id is kebab-case, [a-z0-9]+(-[a-z0-9]+)* (R-020).
    [InlineData("id", "\"Github-Classic\"", "Opsec rules shape 0: key 'id' must be kebab-case ([a-z0-9]+(-[a-z0-9]+)*), but 'Github-Classic' is not.")]
    [InlineData("id", "\"github_classic\"", "Opsec rules shape 0: key 'id' must be kebab-case ([a-z0-9]+(-[a-z0-9]+)*), but 'github_classic' is not.")]
    [InlineData("id", "\"-x\"", "Opsec rules shape 0: key 'id' must be kebab-case ([a-z0-9]+(-[a-z0-9]+)*), but '-x' is not.")]
    [InlineData("id", "\"x--y\"", "Opsec rules shape 0: key 'id' must be kebab-case ([a-z0-9]+(-[a-z0-9]+)*), but 'x--y' is not.")]
    [InlineData("id", "\"x-\"", "Opsec rules shape 0: key 'id' must be kebab-case ([a-z0-9]+(-[a-z0-9]+)*), but 'x-' is not.")]
    [InlineData("id", "\"a secret\"", "Opsec rules shape 0: key 'id' must be kebab-case")]
    // hyphenJoinsWord is a boolean when present (R-021): any other JSON type refuses the file.
    [InlineData("hyphenJoinsWord", "\"true\"", "Opsec rules shape 0 ('a-secret'): key 'hyphenJoinsWord'")]
    [InlineData("hyphenJoinsWord", "1", "Opsec rules shape 0 ('a-secret'): key 'hyphenJoinsWord'")]
    [InlineData("hyphenJoinsWord", "0", "Opsec rules shape 0 ('a-secret'): key 'hyphenJoinsWord'")]
    [InlineData("hyphenJoinsWord", "null", "Opsec rules shape 0 ('a-secret'): key 'hyphenJoinsWord'")]
    [InlineData("hyphenJoinsWord", "[]", "Opsec rules shape 0 ('a-secret'): key 'hyphenJoinsWord'")]
    [InlineData("hyphenJoinsWord", "{}", "Opsec rules shape 0 ('a-secret'): key 'hyphenJoinsWord'")]
    [InlineData("rule", "\"\"", "Opsec rules shape 0 ('a-secret'): key 'rule' must be a non-empty string")]
    [InlineData("rule", "\"SYO0001\"", "Opsec rules shape 0 ('a-secret'): key 'rule' must be 'SYO0002' or 'SYO0003'")]
    [InlineData("kind", "\"\"", "Opsec rules shape 0 ('a-secret'): key 'kind' must be a non-empty string")]
    [InlineData("pattern", "\"\"", "Opsec rules shape 0 ('a-secret'): key 'pattern' must be a non-empty string")]
    [InlineData("description", "null", "Opsec rules shape 0 ('a-secret'): key 'description' must be a non-empty string")]
    [InlineData("pattern", "\"qq(\"", "Opsec rules shape 0 ('a-secret'): the pattern does not compile (NonBacktracking, CultureInvariant)")]
    [InlineData("pattern", "\"(?<=x)qq\"", "Opsec rules shape 0 ('a-secret'): the pattern does not compile")]
    [InlineData("pattern", "\"(q)\\\\1\"", "Opsec rules shape 0 ('a-secret'): the pattern does not compile")]
    public void A_shape_field_the_reader_refuses_is_an_InvalidDataException_naming_the_shape(string key, string? json, string expected)
    {
        // A null value drops the key; the lookbehind and the backreference are the constructs NonBacktracking refuses.
        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => OpsecRules.Parse(Doc(ShapeWith(key, json), Address)));

        Assert.Contains(expected, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("github-classic")]
    [InlineData("a1-b2")]
    [InlineData("x")]
    [InlineData("7")]
    [InlineData("a-b-c-d")]
    public void A_kebab_case_id_loads(string id)
        => Assert.Equal(id, Assert.Single(OpsecRules.Parse(Doc(ShapeWith("id", "\"" + id + "\""), Address)).Of("SYO0002")).Id);

    [Theory]
    // Absent or false: a hyphen before the match is a boundary, so "x-qq123" is a hit; true: the hyphen joins the word.
    [InlineData(null, 1)]
    [InlineData("false", 1)]
    [InlineData("true", 0)]
    public void HyphenJoinsWord_is_read_as_a_boolean_and_absent_means_false(string? json, int hits)
    {
        OpsecRules rules = OpsecRules.Parse(Doc(json is null ? Secret : ShapeWith("hyphenJoinsWord", json), Address));
        SecretShapeRule rule = new(rules.Of("SYO0002"));

        List<Sy11a.Gate.Finding> hyphen = [];
        rule.Check(new ScannedFile("a.txt", "a.txt", "x-qq123 y", Bytes: null), hyphen);
        List<Sy11a.Gate.Finding> space = [];
        rule.Check(new ScannedFile("a.txt", "a.txt", "x qq123 y", Bytes: null), space);

        Assert.Equal(hits, hyphen.Count);
        // A space stays a boundary whatever the flag says.
        _ = Assert.Single(space);
    }

    [Theory]
    // m6 of the review of #1300/#1305: the classifiers of SYO0003 are the three engagement ids; a file that drops one of them
    // would turn a kind off without a word, so the reader refuses it and names the missing id.
    [InlineData("email-address", Ipv4 + "," + Ipv6)]
    [InlineData("ipv4-public", Email + "," + Ipv6)]
    [InlineData("ipv6-public", Email + "," + Ipv4)]
    public void A_file_missing_one_engagement_id_is_refused_naming_the_id(string missing, string engagement)
    {
        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => OpsecRules.Parse(Doc(Secret, engagement)));

        Assert.Contains("opsec-rules.json", refused.Message, StringComparison.Ordinal);
        Assert.Contains(missing, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    // m6: hyphenJoinsWord is a bound of the secret walk (R-021); on an SYO0003 shape it would mean nothing, so it refuses.
    [InlineData("email-address")]
    [InlineData("ipv4-public")]
    [InlineData("ipv6-public")]
    public void HyphenJoinsWord_on_an_engagement_shape_is_refused_naming_the_shape(string id)
    {
        string engagement = string.Join(
            ',',
            new[] { Email, Ipv4, Ipv6 }.Select(shape => shape.Contains("\"" + id + "\"", StringComparison.Ordinal)
                ? shape.Replace("\"rule\"", "\"hyphenJoinsWord\":true,\"rule\"", StringComparison.Ordinal)
                : shape));
        Assert.Contains("hyphenJoinsWord", engagement, StringComparison.Ordinal);

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => OpsecRules.Parse(Doc(Secret, engagement)));

        Assert.Contains(id, refused.Message, StringComparison.Ordinal);
        Assert.Contains("hyphenJoinsWord", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_valid_file_keeps_its_shapes_in_file_order_and_by_rule()
    {
        OpsecRules rules = OpsecRules.Parse(Doc(Secret, Address));

        Assert.Equal(["a-secret", "email-address", "ipv4-public", "ipv6-public"], rules.Shapes.Select(static shape => shape.Id), StringComparer.Ordinal);
        OpsecShape secret = Assert.Single(rules.Of("SYO0002"));
        Assert.Equal(("a-secret", "SYO0002", "a secret", "d"), (secret.Id, secret.Rule, secret.Kind, secret.Description));
        Assert.Equal(["email-address", "ipv4-public", "ipv6-public"], rules.Of("SYO0003").Select(static shape => shape.Id), StringComparer.Ordinal);
        Assert.Empty(rules.Of("SYO0001"));
    }

    [Fact]
    public void The_shipped_file_loads_once_with_one_shape_per_family()
    {
        OpsecRules shipped = OpsecRules.Embedded;

        Assert.Same(shipped, OpsecRules.Embedded);
        Assert.Equal(
            [
                "aws-access-key", "github-classic", "github-fine-grained", "google-api-key", "openai-api-key", "pem-private-key",
                "slack-token", "stripe-live-key",
            ],
            shipped.Of("SYO0002").Select(static shape => shape.Id),
            StringComparer.Ordinal);
        Assert.Equal(["email-address", "ipv4-public", "ipv6-public"], shipped.Of("SYO0003").Select(static shape => shape.Id), StringComparer.Ordinal);
        Assert.Equal(11, shipped.Shapes.Count);
        // The kinds the findings' messages spell (R-024).
        Assert.Equal(
            [
                "AWS access key id", "GitHub token", "GitHub token", "Google API key", "OpenAI-style API key", "PEM private key header",
                "Slack token", "Stripe live secret key", "email address", "public IPv4 address", "public IPv6 address",
            ],
            shipped.Of("SYO0002").Concat(shipped.Of("SYO0003")).Select(static shape => shape.Kind),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Every_shipped_pattern_is_compiled_NonBacktracking_and_CultureInvariant_with_text_in_every_field()
    {
        Assert.All(OpsecRules.Embedded.Shapes, shape =>
        {
            Assert.Equal(RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, shape.Pattern.Options);
            Assert.False(string.IsNullOrWhiteSpace(shape.Kind), shape.Id + " has no kind");
            Assert.False(string.IsNullOrWhiteSpace(shape.Description), shape.Id + " has no description");
            // A pattern that can match the empty string would be a shape that fires on nothing; none of the shipped ones can.
            Assert.False(shape.Pattern.IsMatch(string.Empty), shape.Id + " matches the empty string");
        });
    }

    [Fact]
    public void The_embedded_bytes_parse_to_the_same_shapes_as_the_loaded_file()
    {
        using Stream? stream = typeof(OpsecRules).Assembly.GetManifestResourceStream("Sy11a.Opsec.opsec-rules.json");
        Assert.NotNull(stream);
        using StreamReader reader = new(stream);

        OpsecRules parsed = OpsecRules.Parse(reader.ReadToEnd());

        Assert.Equal(
            OpsecRules.Embedded.Shapes.Select(static shape => (shape.Id, shape.Rule, shape.Kind, shape.Pattern.ToString())),
            parsed.Shapes.Select(static shape => (shape.Id, shape.Rule, shape.Kind, shape.Pattern.ToString())));
    }
}
