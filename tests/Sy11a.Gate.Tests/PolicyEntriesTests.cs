using System.Text.Json;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The entry helpers the package policy readers share (RuleKinds, ProfileOptions, the opsec shape file): the describe that
/// places an error on an entry, the non-empty string and kebab-case reads, and the one-pass key check - each pinned on its own
/// here, beside the reader rows that reach them through a file.
/// </summary>
public sealed class PolicyEntriesTests
{
    private static readonly PolicyEntries _entries = new("Sample entry");

    private static JsonElement Json(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static string Refusal(Action read) => Assert.Throws<InvalidDataException>(read).Message;

    [Theory]
    [InlineData(0, null, "Sample entry 0")]
    [InlineData(12, "an-id", "Sample entry 12 ('an-id')")]
    public void Describe_names_the_noun_the_index_and_the_key_when_known(int index, string? key, string expected)
        => Assert.Equal(expected, _entries.Describe(index, key));

    [Theory]
    [InlineData("\"text\"", "text")]
    [InlineData("\" \"", " ")]
    public void ReadNonEmptyString_answers_a_string_with_any_character(string json, string expected)
        => Assert.Equal(expected, _entries.ReadNonEmptyString(0, "k", "field", Json(json)));

    [Theory]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("3")]
    [InlineData("[\"a\"]")]
    public void ReadNonEmptyString_refuses_an_empty_string_and_every_other_kind(string json)
        => Assert.Equal("Sample entry 2 ('k'): key 'field' must be a non-empty string.", Refusal(() => _entries.ReadNonEmptyString(2, "k", "field", Json(json))));

    [Theory]
    [InlineData("\"a\"")]
    [InlineData("\"var-vs-explicit\"")]
    [InlineData("\"a1-2b\"")]
    public void ReadKebabCase_answers_a_kebab_case_name(string json)
        => Assert.Equal(Json(json).GetString(), _entries.ReadKebabCase(0, key: null, "variant", Json(json)));

    [Theory]
    [InlineData("Var")]
    [InlineData("a--b")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("a_b")]
    [InlineData("a b")]
    public void ReadKebabCase_refuses_a_name_that_is_not_kebab_case(string name)
    {
        Assert.Equal(
            "Sample entry 0: key 'variant' must be kebab-case ([a-z0-9]+(-[a-z0-9]+)*), but '" + name + "' is not.",
            Refusal(() => _entries.ReadKebabCase(0, key: null, "variant", Json("\"" + name + "\""))));
    }

    [Fact]
    public void ReadKebabCase_refuses_an_empty_value_as_an_empty_string()
        => Assert.Equal("Sample entry 0: key 'variant' must be a non-empty string.", Refusal(() => _entries.ReadKebabCase(0, key: null, "variant", Json("\"\""))));

    [Theory]
    // An unknown key before the name key: the entry has no name yet.
    [InlineData("""{"note":1,"id":"x"}""", "Sample entry 3: unknown key 'note'.")]
    // After the name key, the error names the entry.
    [InlineData("""{"id":"x","note":1}""", "Sample entry 3 ('x'): unknown key 'note'.")]
    [InlineData("""{"id":"x","reason":"a","reason":"b"}""", "Sample entry 3 ('x'): key 'reason' appears more than once.")]
    // A repeated name key is refused, and the error names the last value read.
    [InlineData("""{"id":"x","id":"y"}""", "Sample entry 3 ('y'): key 'id' appears more than once.")]
    [InlineData("""{"id":"x"}""", "Sample entry 3 ('x'): key 'reason' is missing.")]
    // A name key that is no string names no entry.
    [InlineData("""{"id":7}""", "Sample entry 3: key 'reason' is missing.")]
    public void RequireKnownKeysExactlyOnce_refuses_an_unknown_a_repeated_and_a_missing_key(string json, string expected)
        => Assert.Equal(expected, Refusal(() => _entries.RequireKnownKeysExactlyOnce(3, Json(json), [with(global::System.StringComparer.Ordinal), "id", "reason", "optional"], ["id", "reason"], "id")));

    [Theory]
    [InlineData("""{"id":"x","reason":"r"}""")]
    [InlineData("""{"reason":"r","optional":null,"id":"x"}""")]
    public void RequireKnownKeysExactlyOnce_passes_every_required_key_once_in_any_order(string json)
        => _entries.RequireKnownKeysExactlyOnce(0, Json(json), [with(global::System.StringComparer.Ordinal), "id", "reason", "optional"], ["id", "reason"], "id");
}
