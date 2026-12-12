using System.Buffers;
using System.Text;
using System.Text.Json;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

/// <summary>
/// The encoder that writes catalog/rules.json with exactly JSON.stringify's escaping (#1347): only a control character,
/// a quote and a backslash are escaped, in JSON.stringify's forms; every other character is written as itself.
/// </summary>
public sealed class StringifyJsonEncoderTests
{
    private static readonly JsonSerializerOptions _options = new()
    {
        Encoder = StringifyJsonEncoder.Instance,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    [Theory]
    [InlineData("a\u00A0b")]
    [InlineData("a\u202Fb")]
    [InlineData("caf\u00E9 \u00DF")]
    [InlineData("\u4E2D\u6587")]
    [InlineData("\U0001F600 smile")]
    [InlineData("x\u007Fy")]
    [InlineData("<a href='x'>&</a> 1+1")]
    [InlineData("plain ascii")]
    public void A_character_json_stringify_leaves_alone_is_written_as_itself(string value) =>
        Assert.Equal("\"" + value + "\"", JsonSerializer.Serialize(value, _options));

    [Theory]
    [InlineData("\"", "\\\"")]
    [InlineData("\\", "\\\\")]
    [InlineData("\b", "\\b")]
    [InlineData("\t", "\\t")]
    [InlineData("\n", "\\n")]
    [InlineData("\f", "\\f")]
    [InlineData("\r", "\\r")]
    [InlineData("\u0000", "\\u0000")]
    [InlineData("\u0001", "\\u0001")]
    [InlineData("\u000B", "\\u000b")]
    [InlineData("\u001F", "\\u001f")]
    [InlineData("a\u00A0\"b\\c\nd\u001Fe", "a\u00A0\\\"b\\\\c\\nd\\u001fe")]
    [InlineData("\U0001F600\"", "\U0001F600\\\"")]
    public void A_character_json_stringify_escapes_is_written_in_its_form(string value, string expected) =>
        Assert.Equal("\"" + expected + "\"", JsonSerializer.Serialize(value, _options));

    [Theory]
    [InlineData(0x00, true)]
    [InlineData(0x1F, true)]
    [InlineData('"', true)]
    [InlineData('\\', true)]
    [InlineData(' ', false)]
    [InlineData(0x7F, false)]
    [InlineData('<', false)]
    [InlineData('\'', false)]
    [InlineData(0xA0, false)]
    [InlineData(0x1F600, false)]
    public void WillEncode_answers_for_the_escaped_set_only(int scalar, bool expected) =>
        Assert.Equal(expected, StringifyJsonEncoder.Instance.WillEncode(scalar));

    [Fact]
    public void The_longest_form_is_six_characters() =>
        Assert.Equal(6, StringifyJsonEncoder.Instance.MaxOutputCharactersPerInputCharacter);

    [Theory]
    [InlineData("a\"b", "a\\\"b")]
    [InlineData("\u0001\u00A0", "\\u0001\u00A0")]
    [InlineData("<&>", "<&>")]
    public void The_encoder_used_directly_gives_the_same_forms(string value, string expected) =>
        Assert.Equal(expected, StringifyJsonEncoder.Instance.Encode(value));

    [Fact]
    public void A_destination_too_small_for_an_escape_is_reported_and_nothing_is_written()
    {
        char[] destination = new char[1];

        OperationStatus status = StringifyJsonEncoder.Instance.Encode(
            "\u0001", destination, out int consumed, out int written, isFinalBlock: true);

        Assert.Equal(OperationStatus.DestinationTooSmall, status);
        Assert.Equal(0, consumed);
        Assert.Equal(0, written);
    }

    // A lone surrogate is not a scalar value: FindFirstCharacterToEncode hands it to the encoder, and System.Text.Json
    // writes the replacement character U+FFFD in its place, raw (U+FFFD is not in the escaped set), on the string path,
    // on the UTF-8 path (the one GenerateCommand takes: it serializes to a stream) and through the encoder used
    // directly. The surrogate comes in as an int: an attribute string stores it as UTF-8, which turns it into
    // replacement characters before the test sees it.
    [Theory]
    [InlineData("a", 0xD800, "b", "a\uFFFDb")]
    [InlineData("a", 0xDC00, "", "a\uFFFD")]
    [InlineData("", 0xDE00, "\"", "\uFFFD\\\"")]
    public void A_lone_surrogate_is_written_as_the_replacement_character(string before, int unit, string after, string expected)
    {
        string value = before + (char)unit + after;

        Assert.Equal("\"" + expected + "\"", JsonSerializer.Serialize(value, _options));
        Assert.Equal("\"" + expected + "\"", Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(value, _options)));
        Assert.Equal(expected, StringifyJsonEncoder.Instance.Encode(value));
    }
}
