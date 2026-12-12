using System.Text.Json;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The readers behind SYG0106 (0010 R-052): the rules of a catalog (id, default severity, decision severity), the severities of a globalconfig, their rank and the name
/// a key is known by, plus the settings-path helper the rule uses to find its files in the diff.
/// </summary>
public sealed class GateSignalsTests
{
    private static IEnumerable<string> Ids(string json) => GateSignals.CatalogRules(json).Select(static rule => rule.Id);

    [Fact]
    public void CatalogRules_are_the_rule_ids_in_the_order_of_the_file()
    {
        const string json = """{ "schemaVersion": 1, "rules": [ { "id": "B1" }, { "id": "A1", "title": "t" }, { "id": "C1" } ] }""";

        Assert.Equal<string>(["B1", "A1", "C1"], Ids(json), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "rules": {} }""")]
    [InlineData("""{ "rules": "x" }""")]
    [InlineData("[]")]
    [InlineData("""{ "other": [ { "id": "A1" } ] }""")]
    public void CatalogRules_of_a_text_with_no_rules_array_throw_a_JsonException(string json)
        => _ = Assert.ThrowsAny<JsonException>(() => GateSignals.CatalogRules(json));

    [Fact]
    public void CatalogRules_skip_rules_that_are_not_objects_and_rules_without_a_usable_id()
    {
        const string json = """{ "rules": [ 1, "x", null, [], {}, { "id": "" }, { "id": 5 }, { "id": null }, { "title": "t" }, { "id": "A1" } ] }""";

        Assert.Equal<string>(["A1"], Ids(json), StringComparer.Ordinal);
    }

    [Fact]
    public void CatalogRules_of_invalid_json_throw_a_JsonException()
        => _ = Assert.ThrowsAny<JsonException>(static () => GateSignals.CatalogRules("{ not json"));

    [Fact]
    public void CatalogRules_read_the_default_severity_and_the_decision_severity()
    {
        const string json = """{ "rules": [ { "id": "A1", "defaultSeverity": "Warning", "decision": { "severity": "error", "reason": null } } ] }""";

        GateSignals.CatalogRule rule = Assert.Single(GateSignals.CatalogRules(json));

        Assert.Equal(new GateSignals.CatalogRule("A1", "Warning", "error"), rule);
    }

    [Theory]
    [InlineData("""{ "id": "A1" }""")]
    [InlineData("""{ "id": "A1", "defaultSeverity": 3, "decision": 5 }""")]
    [InlineData("""{ "id": "A1", "defaultSeverity": null, "decision": null }""")]
    [InlineData("""{ "id": "A1", "defaultSeverity": ["warning"], "decision": "error" }""")]
    [InlineData("""{ "id": "A1", "decision": {} }""")]
    [InlineData("""{ "id": "A1", "decision": { "severity": 4 } }""")]
    [InlineData("""{ "id": "A1", "decision": { "severity": null } }""")]
    [InlineData("""{ "id": "A1", "decision": { "severity": { "x": "error" } } }""")]
    public void A_missing_or_non_string_default_severity_and_decision_severity_are_null(string rule)
    {
        GateSignals.CatalogRule read = Assert.Single(GateSignals.CatalogRules("{ \"rules\": [ " + rule + " ] }"));

        Assert.Equal(new GateSignals.CatalogRule("A1", DefaultSeverity: null, Decision: null), read);
    }

    [Fact]
    public void A_decision_severity_is_read_without_a_default_severity_and_the_other_way_round()
    {
        const string json = """
            { "rules": [
              { "id": "A1", "decision": { "severity": "warning" } },
              { "id": "B1", "defaultSeverity": "error" } ] }
            """;

        Assert.Equal(
            [new GateSignals.CatalogRule("A1", DefaultSeverity: null, Decision: "warning"), new GateSignals.CatalogRule("B1", DefaultSeverity: "error", Decision: null)],
            GateSignals.CatalogRules(json));
    }

    [Fact]
    public void Severities_read_the_three_key_forms_in_the_order_of_the_file()
    {
        string text = string.Join(
            '\n',
            "is_global = true",
            "dotnet_analyzer_diagnostic.severity = error",
            "dotnet_diagnostic.CA1003.severity = warning",
            "dotnet_analyzer_diagnostic.category-Style.severity = suggestion");

        Assert.Equal(
            [
                new GateSignals.Severity("dotnet_analyzer_diagnostic.severity", "error"),
                new GateSignals.Severity("dotnet_diagnostic.CA1003.severity", "warning"),
                new GateSignals.Severity("dotnet_analyzer_diagnostic.category-Style.severity", "suggestion"),
            ],
            GateSignals.Severities(text));
    }

    [Fact]
    public void Severities_skip_comments_blank_lines_and_other_keys()
    {
        string text = string.Join(
            '\n',
            "# dotnet_diagnostic.CA1.severity = error",
            "; dotnet_diagnostic.CA2.severity = error",
            string.Empty,
            "   ",
            "dotnet_diagnostic.CA3.severity = warning",
            "dotnet_diagnostic.CA4.other = error",
            "dotnet_diagnostic..severity = error",
            "dotnet_analyzer_diagnostic.category-.severity = error",
            "dotnet_style_qualification = true",
            "no equals sign here");

        Assert.Equal([new GateSignals.Severity("dotnet_diagnostic.CA3.severity", "warning")], GateSignals.Severities(text));
    }

    [Fact]
    public void Severities_read_crlf_text_and_spaces_around_the_equals_sign()
    {
        const string text = "dotnet_diagnostic.CA1.severity=error\r\n  dotnet_diagnostic.CA2.severity   =   warning  \r\n";

        Assert.Equal(
            [
                new GateSignals.Severity("dotnet_diagnostic.CA1.severity", "error"),
                new GateSignals.Severity("dotnet_diagnostic.CA2.severity", "warning"),
            ],
            GateSignals.Severities(text));
    }

    [Fact]
    public void Severities_of_an_empty_text_are_empty()
        => Assert.Empty(GateSignals.Severities(string.Empty));

    [Fact]
    public void A_later_line_for_the_same_key_wins_and_the_key_keeps_its_first_place()
    {
        string text = string.Join(
            '\n',
            "dotnet_diagnostic.CA1.severity = none",
            "dotnet_diagnostic.CA2.severity = warning",
            "dotnet_diagnostic.CA1.severity = error");

        Assert.Equal(
            [
                new GateSignals.Severity("dotnet_diagnostic.CA1.severity", "error"),
                new GateSignals.Severity("dotnet_diagnostic.CA2.severity", "warning"),
            ],
            GateSignals.Severities(text));
    }

    [Theory]
    [InlineData("Error", 4)]
    [InlineData("WARNING", 3)]
    [InlineData("None", 0)]
    public void Rank_ignores_the_case_of_the_severity(string severity, int rank)
        => Assert.Equal(rank, GateSignals.Rank(severity));

    [Fact]
    public void Severities_read_a_colon_separator()
        => Assert.Equal([new GateSignals.Severity("dotnet_diagnostic.CA1.severity", "error")], GateSignals.Severities("dotnet_diagnostic.CA1.severity: error"));

    [Theory]
    [InlineData("dotnet_diagnostic.CA1.severity = error: x", "error: x")]
    [InlineData("dotnet_diagnostic.CA1.severity : error = x", "error = x")]
    public void The_first_of_equals_and_colon_is_the_separator(string line, string value)
        => Assert.Equal([new GateSignals.Severity("dotnet_diagnostic.CA1.severity", value)], GateSignals.Severities(line));

    [Theory]
    [InlineData("dotnet_diagnostic.CA1.severity = error # why")]
    [InlineData("dotnet_diagnostic.CA1.severity = error ; why")]
    [InlineData("dotnet_diagnostic.CA1.severity = error# why")]
    public void An_inline_comment_is_cut_from_the_value(string line)
        => Assert.Equal([new GateSignals.Severity("dotnet_diagnostic.CA1.severity", "error")], GateSignals.Severities(line));

    [Fact]
    public void Mixed_case_keys_are_read_and_merged_with_the_lower_case_key_and_the_later_line_wins()
    {
        const string text = "dotnet_diagnostic.ca1234.severity = none\nDOTNET_DIAGNOSTIC.ca1234.SEVERITY = error\n";

        GateSignals.Severity only = Assert.Single(GateSignals.Severities(text));

        Assert.Equal("error", only.Value);
        Assert.Equal("ca1234", GateSignals.NameOf(only.Key));
    }

    [Fact]
    public void A_mixed_case_key_is_a_severity_key()
        => Assert.Single(GateSignals.Severities("Dotnet_Analyzer_Diagnostic.Severity = warning"));

    [Theory]
    [InlineData("none", 0)]
    [InlineData("silent", 1)]
    [InlineData("suggestion", 2)]
    [InlineData("warning", 3)]
    [InlineData("error", 4)]
    public void Rank_orders_the_five_severities(string severity, int rank)
        => Assert.Equal(rank, GateSignals.Rank(severity));

    [Theory]
    [InlineData("default")]
    [InlineData("hidden")]
    [InlineData("")]
    public void Rank_of_default_and_of_an_unknown_value_is_null(string severity)
        => Assert.Null(GateSignals.Rank(severity));

    [Theory]
    [InlineData("dotnet_diagnostic.CA1003.severity", "CA1003")]
    [InlineData("dotnet_analyzer_diagnostic.category-Style.severity", "category-Style")]
    [InlineData("dotnet_analyzer_diagnostic.severity", "dotnet_analyzer_diagnostic.severity")]
    [InlineData("something.else", "something.else")]
    public void NameOf_names_a_rule_a_category_or_keeps_the_key(string key, string name)
        => Assert.Equal(name, GateSignals.NameOf(key));

    [Theory]
    [InlineData("./catalog/rules.json", "catalog/rules.json")]
    [InlineData("/catalog/rules.json", "catalog/rules.json")]
    [InlineData("catalog/rules.json", "catalog/rules.json")]
    public void FromRoot_makes_a_settings_path_repository_relative(string written, string expected)
        => Assert.Equal(expected, PathGlob.FromRoot(written));
}
