using static Sy11a.Opsec.SmallTests.ShapeRows;
using static Sy11a.Opsec.SmallTests.SyntheticShapes;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// SYO0002 on one scanned file (case 0013 R-021, R-023, R-024): one hit per family at its first character, the quantifier's
/// bounds (one character short, one too long, inside a longer word), ordinary hyphenated words, the path at 1:1, binary blobs
/// skipped, and a message that names the kind and the shape id only. Every value is synthetic (<see cref="SyntheticShapes"/>).
/// </summary>
public sealed class SecretShapeRuleTests
{
    public static TheoryData<string, string> OneValuePerShape()
    {
        TheoryData<string, string> rows = [];
        foreach ((string id, string value) in OnePerSecretShape)
        {
            rows.Add(id, value);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(OneValuePerShape))]
    public void A_value_of_each_family_is_one_finding_at_its_first_character(string id, string value)
    {
        Assert.Equal("1:3:" + id, OnALine(Secrets, value));
        Assert.Equal("2:1:" + id, Spelled(Secrets, Text("first\r\n" + value + "\r\n")));
    }

    [Theory]
    [InlineData("ghp_")]
    [InlineData("gho_")]
    [InlineData("ghu_")]
    [InlineData("ghs_")]
    [InlineData("ghr_")]
    public void Every_classic_GitHub_prefix_is_a_hit(string prefix)
        => Assert.Equal("1:3:github-classic", OnALine(Secrets, Token(prefix, 'z', 36)));

    [Theory]
    [InlineData("AKIA", 'Q', 16, "aws-access-key")]
    [InlineData("ASIA", '7', 16, "aws-access-key")]
    [InlineData("sk_live_", 'q', 24, "stripe-live-key")]
    [InlineData("rk_live_", 'Q', 24, "stripe-live-key")]
    [InlineData("github_pat_", '_', 82, "github-fine-grained")]
    [InlineData("AIza", '-', 35, "google-api-key")]
    [InlineData("sk-", '_', 20, "openai-api-key")]
    public void Each_prefix_and_alphabet_of_a_family_is_a_hit(string prefix, char filler, int count, string id)
        => Assert.Equal("1:3:" + id, OnALine(Secrets, Token(prefix, filler, count)));

    [Theory]
    // One character short of the family's count.
    [InlineData("ghp_", 'Q', 35)]
    [InlineData("github_pat_", 'Q', 81)]
    [InlineData("AKIA", 'Q', 15)]
    [InlineData("AIza", 'Q', 34)]
    [InlineData("sk-", 'Q', 19)]
    [InlineData("sk_live_", 'Q', 23)]
    // One character too long for an exact count: the token runs on, so it is not the family's shape.
    [InlineData("ghp_", 'Q', 37)]
    [InlineData("github_pat_", 'Q', 83)]
    [InlineData("AKIA", 'Q', 17)]
    [InlineData("AIza", 'Q', 36)]
    // The wrong alphabet: an AWS key id is upper case, a classic GitHub token has no hyphen.
    [InlineData("AKIA", 'q', 16)]
    [InlineData("ghp_", '-', 36)]
    // A prefix of no family.
    [InlineData("ghx_", 'Q', 36)]
    [InlineData("AKIB", 'Q', 16)]
    [InlineData("pk_live_", 'Q', 24)]
    [InlineData("sk_test_", 'Q', 24)]
    public void A_value_outside_the_family_bounds_is_no_hit(string prefix, char filler, int count)
        => Assert.Equal(string.Empty, OnALine(Secrets, Token(prefix, filler, count)));

    [Theory]
    // m5 of the review of #1300/#1305: a match fuses with a following character of its own body class only. Neither the AWS
    // key id nor the classic GitHub token has a hyphen or an underscore in its body, so a suffix behind one is a new word.
    [InlineData("AKIA", 16, "-backup", "aws-access-key")]
    [InlineData("AKIA", 16, "_old", "aws-access-key")]
    [InlineData("ghp_", 36, "_old", "github-classic")]
    [InlineData("ghp_", 36, "-backup", "github-classic")]
    public void A_suffix_behind_a_character_outside_the_body_class_keeps_the_hit(string prefix, int count, string suffix, string id)
        => Assert.Equal("1:3:" + id, OnALine(Secrets, Token(prefix, 'Q', count) + suffix));

    [Fact]
    public void A_classic_GitHub_token_one_body_character_too_long_stays_no_hit()
    {
        Assert.Equal(string.Empty, OnALine(Secrets, Token("ghp_", 'Q', 37)));
        Assert.Equal(string.Empty, OnALine(Secrets, Token("ghp_", 'Q', 36) + "7"));
        Assert.Equal(string.Empty, OnALine(Secrets, Token("AKIA", 'Q', 16) + "Z"));
    }

    [Theory]
    [InlineData("x")]
    [InlineData("7")]
    [InlineData("_")]
    public void A_value_inside_a_longer_word_is_no_hit(string before)
    {
        Assert.All(OnePerSecretShape.Where(static shape => shape.Id is not "pem-private-key"), shape =>
            Assert.Equal(string.Empty, OnALine(Secrets, before + shape.Value)));
    }

    [Theory]
    [InlineData("(", ")")]
    [InlineData("\"", "\",")]
    [InlineData("=", ";")]
    [InlineData("/", ".")]
    [InlineData("-", " ")]
    public void A_value_between_punctuation_is_a_hit(string before, string after)
    {
        // A hyphen before sk- is part of a word (R-021, amended 2026-11-17): that pair is pinned as no hit below.
        (string Id, string Value)[] shapes = [.. OnePerSecretShape.Where(shape => !(before is "-" && shape.Id is "openai-api-key"))];

        Assert.NotEmpty(shapes);
        Assert.All(shapes, shape =>
            Assert.Equal("1:4:" + shape.Id, OnALine(Secrets, before + shape.Value + after)));
    }

    [Theory]
    [InlineData("-")]
    [InlineData("x-")]
    [InlineData("word-")]
    [InlineData("multi-part-word-")]
    [InlineData("7-")]
    [InlineData("_-")]
    public void A_hyphen_directly_before_sk_is_part_of_the_word_and_no_hit(string before)
    {
        Assert.Equal(string.Empty, OnALine(Secrets, before + Token("sk-", 'Q', 20)));
        Assert.Equal(string.Empty, Spelled(Secrets, Text(before + Token("sk-", 'Q', 20))));
    }

    [Theory]
    [InlineData("=")]
    [InlineData(":")]
    [InlineData("\"")]
    [InlineData("'")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Punctuation_and_whitespace_directly_before_sk_stay_a_boundary(string before)
    {
        Assert.Equal("1:4:openai-api-key", OnALine(Secrets, before + Token("sk-", 'Q', 20)));
        Assert.Equal("1:7:openai-api-key", OnALine(Secrets, "key" + before + Token("sk-", 'Q', 20)));
    }

    [Fact]
    public void An_sk_value_at_the_start_of_a_line_is_a_hit()
    {
        Assert.Equal("1:1:openai-api-key", Spelled(Secrets, Text(Token("sk-", 'Q', 20))));
        Assert.Equal("2:1:openai-api-key", Spelled(Secrets, Text("first\n" + Token("sk-", 'Q', 20) + "\n")));
    }

    [Fact]
    public void A_hyphen_directly_before_every_other_secret_shape_is_a_boundary_and_a_hit()
    {
        (string Id, string Value)[] others = [.. OnePerSecretShape.Where(static shape => shape.Id is not "openai-api-key")];

        Assert.NotEmpty(others);
        Assert.All(others, shape =>
        {
            Assert.Equal("1:8:" + shape.Id, OnALine(Secrets, "word-" + shape.Value));
            Assert.Equal("1:2:" + shape.Id, Spelled(Secrets, Text("-" + shape.Value)));
        });
    }

    [Fact]
    public void Only_the_sk_shape_of_the_shipped_file_lets_a_hyphen_join_the_word()
    {
        // The flag of the rule file (R-021): openai-api-key alone; a word hyphen before any other family keeps the hit.
        Assert.Equal(
            "1:8:aws-access-key 1:59:openai-api-key",
            OnALine(Secrets, "word-" + Token("AKIA", 'Q', 16) + " word-" + Token("sk-", 'Q', 20) + " =" + Token("sk-", 'Q', 20)));
    }

    [Theory]
    [InlineData("pip install sk-learn")]
    [InlineData("the scikit-learn and sk-image packages")]
    [InlineData("a risk-assessment-framework-overview-document")]
    [InlineData("ask-questions-about-everything-here-today")]
    [InlineData("desk-and-chair-arrangements-for-everybody")]
    [InlineData("xoxb-no-digits-here and xoxc-1234-abcd and xoxb-1234")]
    [InlineData("-----BEGIN PUBLIC KEY----- and -----BEGIN DH PRIVATE KEY----- and -----BEGIN CERTIFICATE-----")]
    [InlineData("ghp_ alone, AKIA alone, AIza alone, github_pat_ alone")]
    public void Ordinary_words_and_neighbouring_formats_are_no_hit(string line)
        => Assert.Equal(string.Empty, Spelled(Secrets, Text(line)));

    [Theory]
    [InlineData("")]
    [InlineData("RSA ")]
    [InlineData("EC ")]
    [InlineData("DSA ")]
    [InlineData("OPENSSH ")]
    [InlineData("ENCRYPTED ")]
    [InlineData("PGP ")]
    public void Every_PEM_private_key_marker_is_a_hit(string marker)
        => Assert.Equal("1:3:pem-private-key", OnALine(Secrets, PemHeader(marker)));

    [Fact]
    public void A_PEM_header_glued_to_its_body_on_one_line_is_a_hit()
    {
        // FAILING UNTIL FIXED: ShapeScan.TokenBounded rejects a match whose last character ('-') is followed by a token
        // character, so a one-line key ("-----BEGIN PRIVATE KEY-----MIIB...") is missed - though the class comment says a PEM
        // header needs no bound of its own.
        Assert.Equal("1:3:pem-private-key", OnALine(Secrets, PemHeader(string.Empty) + Token("MIIB", 'Q', 8)));
    }

    [Fact]
    public void A_Slack_token_takes_any_number_of_segments_and_every_letter_of_the_family()
    {
        string[] tokens = [.. "abprs".Select(static letter => "xox" + letter + "-" + Token("1", '2', 5) + "-" + Token("a", 'B', 5) + "-" + Token("9", 'c', 3))];

        Assert.Equal("1:1:slack-token 1:25:slack-token 1:49:slack-token 1:73:slack-token 1:97:slack-token", Spelled(Secrets, Text(string.Join(' ', tokens))));
    }

    [Fact]
    public void Two_values_on_one_line_and_on_later_lines_are_one_finding_each()
    {
        string classic = Token("ghp_", 'Q', 36);

        Assert.Equal(
            "1:1:aws-access-key 3:1:github-classic 3:46:github-classic",
            Spelled(Secrets, Text(Token("AKIA", 'Q', 16) + "\n\n" + classic + " and " + classic)));
    }

    [Fact]
    public void The_path_itself_is_scanned_and_a_hit_there_is_at_1_1()
    {
        string token = Token("ghp_", 'Q', 36);

        Assert.Equal("1:1:github-classic", Spelled(Secrets, Text("clean\n", "keys/" + token + ".txt")));
        // The path hit and a content hit at 1:1 are one leak, shown once; a content hit elsewhere is its own finding.
        Assert.Equal("1:1:github-classic", Spelled(Secrets, Text(token + "\n", token)));
        Assert.Equal("1:1:github-classic 1:3:github-classic", Spelled(Secrets, Text("x " + token + "\n", token)));
    }

    [Fact]
    public void A_binary_blob_is_never_scanned_for_shapes_but_its_path_is()
    {
        string token = Token("AKIA", 'Q', 16);

        Assert.Equal(string.Empty, Spelled(Secrets, Binary("x " + token + " y")));
        Assert.Equal("1:1:aws-access-key", Spelled(Secrets, Binary("clean", "blobs/" + token + ".bin")));
    }

    [Fact]
    public void No_message_or_path_of_a_finding_holds_the_matched_text()
    {
        List<Sy11a.Gate.Finding> findings = [];

        Secrets.Check(Text(string.Join('\n', OnePerSecretShape.Select(static shape => shape.Value))), findings);

        Assert.Equal(OnePerSecretShape.Count, findings.Count);
        // Every synthetic value carries a run of its filler or the PEM BEGIN marker; no message holds either.
        Assert.All(findings, finding =>
        {
            Assert.DoesNotContain("QQQ", finding.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BEGIN", finding.Message, StringComparison.OrdinalIgnoreCase);
        });
    }
}
