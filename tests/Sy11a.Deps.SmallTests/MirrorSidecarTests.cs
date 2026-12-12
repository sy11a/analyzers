using System.Text;
using System.Text.Json;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The sidecar of a mirrored file (0011 R-020): what it writes, what it reads back, and the many ways a hand-edited, planted
/// or damaged sidecar must read as nothing. All in memory.
/// </summary>
public sealed class MirrorSidecarTests
{
    private const string Url = "https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json";

    private const string Sha = "97a6e54bc74c651ab3c55657191db9adec6c63b05ca54e4205327cfd97a8fb70";

    private const string Good =
        "{\"url\":\"" + Url + "\",\"fetchedAt\":\"2026-10-25T12:00:00.0000000+00:00\",\"size\":1807090,\"sha256\":\"" + Sha + "\"}";

    private static readonly DateTimeOffset _at = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    private static MirrorSidecar? Parse(string json) => MirrorSidecar.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void ToJson_then_Parse_gives_the_same_sidecar()
    {
        MirrorSidecar sidecar = new(new Uri(Url), _at, 1807090, Sha);

        MirrorSidecar? parsed = MirrorSidecar.Parse(sidecar.ToJson());

        Assert.Equal(sidecar, parsed);
    }

    [Fact]
    public void ToJson_writes_four_members_and_nothing_else_in_a_fixed_order()
    {
        MirrorSidecar sidecar = new(new Uri(Url), _at, 12, Sha);

        using JsonDocument document = JsonDocument.Parse(sidecar.ToJson());

        Assert.Equal(["url", "fetchedAt", "size", "sha256"], [.. document.RootElement.EnumerateObject().Select(member => member.Name)]);
        Assert.Equal(Url, document.RootElement.GetProperty("url").GetString());
        Assert.Equal(12, document.RootElement.GetProperty("size").GetInt64());
        Assert.Equal(Sha, document.RootElement.GetProperty("sha256").GetString());
    }

    [Fact]
    public void ToJson_writes_the_absolute_uri_form_of_the_url()
    {
        MirrorSidecar sidecar = new(new Uri("https://example.test/a b.json"), _at, 1, Sha);

        using JsonDocument document = JsonDocument.Parse(sidecar.ToJson());

        Assert.Equal("https://example.test/a%20b.json", document.RootElement.GetProperty("url").GetString());
    }

    [Fact]
    public void ToJson_writes_the_fetch_time_in_UTC_in_the_round_trip_form()
    {
        DateTimeOffset local = new(2026, 10, 25, 14, 30, 0, TimeSpan.FromHours(2));
        MirrorSidecar sidecar = new(new Uri(Url), local, 1, Sha);

        using JsonDocument document = JsonDocument.Parse(sidecar.ToJson());

        Assert.Equal("2026-10-25T12:30:00.0000000+00:00", document.RootElement.GetProperty("fetchedAt").GetString());
        MirrorSidecar? parsed = MirrorSidecar.Parse(sidecar.ToJson());
        Assert.NotNull(parsed);
        Assert.Equal(local, parsed.FetchedAt);
        Assert.Equal(TimeSpan.Zero, parsed.FetchedAt.Offset);
    }

    [Fact]
    public void Parse_reads_the_form_the_cache_files_have_with_an_escaped_plus_sign()
    {
        string json = Good.Replace("+00:00", "\\u002B00:00", StringComparison.Ordinal);

        MirrorSidecar? parsed = Parse(json);

        Assert.NotNull(parsed);
        Assert.Equal(_at, parsed.FetchedAt);
    }

    [Fact]
    public void Parse_accepts_trailing_whitespace_after_the_object()
    {
        Assert.NotNull(Parse(Good + "\n"));
        Assert.NotNull(Parse(Good + "  \r\n"));
    }

    [Fact]
    public void Parse_reads_the_good_sample()
    {
        MirrorSidecar? parsed = Parse(Good);

        Assert.Equal(new MirrorSidecar(new Uri(Url), _at, 1807090, Sha), parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    [InlineData("{}")]
    [InlineData("{")]
    public void Parse_gives_null_for_input_that_is_not_a_sidecar_object(string json)
        => Assert.Null(Parse(json));

    [Fact]
    public void Parse_gives_null_for_a_truncated_sidecar()
    {
        Assert.Null(Parse(Good[..^2]));
        Assert.Null(Parse(Good[..20]));
    }

    [Theory]
    [InlineData("url")]
    [InlineData("fetchedAt")]
    [InlineData("size")]
    [InlineData("sha256")]
    public void Parse_gives_null_when_one_of_the_four_members_is_missing(string member)
    {
        using JsonDocument document = JsonDocument.Parse(Good);
        string without = "{" + string.Join(
            ',',
            document.RootElement.EnumerateObject()
                .Where(property => !string.Equals(property.Name, member, StringComparison.Ordinal))
                .Select(property => $"\"{property.Name}\":{property.Value.GetRawText()}")) + "}";

        Assert.Null(Parse(without));
    }

    [Theory]
    [InlineData("\"size\":1807090", "\"size\":\"1807090\"")]
    [InlineData("\"size\":1807090", "\"size\":1807090.5")]
    [InlineData("\"size\":1807090", "\"size\":99999999999999999999999")]
    [InlineData("\"size\":1807090", "\"size\":null")]
    [InlineData("\"size\":1807090", "\"size\":true")]
    [InlineData("\"size\":1807090", "\"size\":[1807090]")]
    [InlineData("\"sha256\":\"" + Sha + "\"", "\"sha256\":null")]
    [InlineData("\"sha256\":\"" + Sha + "\"", "\"sha256\":5")]
    [InlineData("\"sha256\":\"" + Sha + "\"", "\"sha256\":[\"" + Sha + "\"]")]
    [InlineData("\"url\":\"" + Url + "\"", "\"url\":5")]
    [InlineData("\"url\":\"" + Url + "\"", "\"url\":null")]
    [InlineData("\"url\":\"" + Url + "\"", "\"url\":{\"href\":\"" + Url + "\"}")]
    [InlineData("\"url\":\"" + Url + "\"", "\"url\":\"relative/path.json\"")]
    [InlineData("\"url\":\"" + Url + "\"", "\"url\":\"\"")]
    [InlineData("\"fetchedAt\":\"2026-10-25T12:00:00.0000000+00:00\"", "\"fetchedAt\":5")]
    [InlineData("\"fetchedAt\":\"2026-10-25T12:00:00.0000000+00:00\"", "\"fetchedAt\":null")]
    [InlineData("\"fetchedAt\":\"2026-10-25T12:00:00.0000000+00:00\"", "\"fetchedAt\":\"2026-10-25\"")]
    [InlineData("\"fetchedAt\":\"2026-10-25T12:00:00.0000000+00:00\"", "\"fetchedAt\":\"yesterday\"")]
    [InlineData("\"fetchedAt\":\"2026-10-25T12:00:00.0000000+00:00\"", "\"fetchedAt\":\"2026-10-25T12:00:00\"")]
    public void Parse_gives_null_for_a_member_of_the_wrong_kind_or_form(string original, string replacement)
    {
        Assert.Contains(original, Good, StringComparison.Ordinal);

        Assert.Null(Parse(Good.Replace(original, replacement, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("x")]
    [InlineData(",")]
    [InlineData("null")]
    public void Parse_gives_null_for_content_after_the_object(string trailing)
    {
        Assert.Null(Parse(Good + trailing));
        Assert.Null(Parse(Good + " " + trailing));
    }

    [Theory]
    [InlineData("/* planted */")]
    [InlineData("// planted\n")]
    public void Parse_gives_null_for_comments(string comment)
    {
        Assert.Null(Parse(comment + Good));
        Assert.Null(Parse(Good + comment));
    }

    [Fact]
    public void Parse_gives_null_for_a_trailing_comma_inside_the_object()
        => Assert.Null(Parse(Good[..^1] + ",}"));

    [Theory]
    [InlineData(65)]
    [InlineData(100)]
    [InlineData(2000)]
    public void Parse_gives_null_for_an_extra_member_nested_deeper_than_64(int depth)
    {
        string nested = ",\"x\":" + new string('[', depth) + new string(']', depth);

        Assert.Null(Parse(Good[..^1] + nested + "}"));
    }

    [Fact]
    public void Parse_gives_null_for_a_sidecar_that_is_itself_nested_deeper_than_64()
    {
        string json = new string('[', 100) + Good + new string(']', 100);

        Assert.Null(Parse(json));
    }

    [Theory]
    [InlineData("\"$type\":\"System.Diagnostics.Process, System.Diagnostics.Process\"")]
    [InlineData("\"$type\":{\"$type\":\"x\"}")]
    [InlineData("\"$id\":\"1\"")]
    [InlineData("\"$ref\":\"1\"")]
    [InlineData("\"$values\":[]")]
    [InlineData("\"extra\":1")]
    public void Parse_gives_null_for_a_member_beyond_the_four_the_writer_emits(string extra)
        => Assert.Null(Parse(Good[..^1] + "," + extra + "}"));

    [Fact]
    public void Sha256Of_is_the_lowercase_hex_of_the_bytes()
    {
        using MemoryStream stream = new("abc"u8.ToArray());

        string hash = MirrorSidecar.Sha256Of(stream);

        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
    }

    [Fact]
    public void Two_sidecars_with_the_same_members_are_equal()
    {
        MirrorSidecar first = new(new Uri(Url), _at, 5, Sha);
        MirrorSidecar second = new(new Uri(Url), _at, 5, Sha);

        Assert.Equal(first, second);
        Assert.NotEqual(first, first with { Size = 6 });
    }
}
