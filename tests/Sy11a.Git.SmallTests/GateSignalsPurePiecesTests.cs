using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The pure pieces behind SYG0106 (0010 R-052, spec C-6), called without a rule or a git: the raise test, the comparison of
/// two globalconfig texts and the comparison of two catalogs.
/// </summary>
public sealed class GateSignalsPurePiecesTests
{
    [Theory]
    [InlineData(GateSignals.WarningRank)]
    [InlineData(GateSignals.ErrorRank)]
    public void With_no_base_rank_a_warning_or_an_error_raises(int headRank)
        => Assert.True(GateSignals.IsRaise(baseRank: null, headRank));

    [Theory]
    [InlineData(GateSignals.NoneRank)]
    [InlineData(GateSignals.SilentRank)]
    [InlineData(GateSignals.SuggestionRank)]
    public void With_no_base_rank_a_suggestion_or_less_does_not_raise(int headRank)
        => Assert.False(GateSignals.IsRaise(baseRank: null, headRank));

    [Theory]
    [InlineData(GateSignals.NoneRank, GateSignals.SilentRank, true)]
    [InlineData(GateSignals.SuggestionRank, GateSignals.WarningRank, true)]
    [InlineData(GateSignals.WarningRank, GateSignals.ErrorRank, true)]
    [InlineData(GateSignals.NoneRank, GateSignals.ErrorRank, true)]
    [InlineData(GateSignals.WarningRank, GateSignals.WarningRank, false)]
    [InlineData(GateSignals.NoneRank, GateSignals.NoneRank, false)]
    [InlineData(GateSignals.ErrorRank, GateSignals.WarningRank, false)]
    [InlineData(GateSignals.WarningRank, GateSignals.NoneRank, false)]
    public void With_a_base_rank_only_a_higher_head_rank_raises(int baseRank, int headRank, bool raises)
        => Assert.Equal(raises, GateSignals.IsRaise(baseRank, headRank));

    [Theory]
    [InlineData("hidden", GateSignals.SilentRank)]
    [InlineData("Info", GateSignals.SuggestionRank)]
    [InlineData("WARNING", GateSignals.WarningRank)]
    [InlineData("error", GateSignals.ErrorRank)]
    public void CatalogRank_ranks_hidden_as_silent_and_info_as_suggestion(string severity, int rank)
        => Assert.Equal(rank, GateSignals.CatalogRank(severity));

    [Theory]
    [InlineData(null)]
    [InlineData("default")]
    [InlineData("loud")]
    public void CatalogRank_of_a_missing_or_unknown_severity_is_null(string? severity)
        => Assert.Null(GateSignals.CatalogRank(severity));

    private static IReadOnlyList<string> Compare(string? baseText, string? headText, bool everyRuleIsError = false, HashSet<string>? reported = null)
        => GlobalConfigSignals.Compare(baseText, headText, reported ?? [with(StringComparer.Ordinal)], everyRuleIsError);

    [Fact]
    public void Compare_names_a_raise_from_a_lower_severity_and_a_raise_of_a_new_key()
    {
        IReadOnlyList<string> signals = Compare(
            "dotnet_diagnostic.CA1.severity = warning\n",
            "dotnet_diagnostic.CA1.severity = error\ndotnet_diagnostic.CA2.severity = warning\n");

        Assert.Equal(["raises CA1 from warning to error", "raises CA2 to warning"], signals);
    }

    [Fact]
    public void Compare_of_a_lowered_or_unchanged_or_new_quiet_key_is_empty()
    {
        IReadOnlyList<string> signals = Compare(
            "dotnet_diagnostic.CA1.severity = error\ndotnet_diagnostic.CA3.severity = warning\n",
            "dotnet_diagnostic.CA1.severity = warning\ndotnet_diagnostic.CA2.severity = suggestion\ndotnet_diagnostic.CA3.severity = warning\n");

        Assert.Empty(signals);
    }

    [Fact]
    public void Compare_of_a_dropped_none_key_is_a_drop_and_of_a_lifted_one_is_a_lift()
    {
        IReadOnlyList<string> signals = Compare(
            "dotnet_diagnostic.CA1.severity = none\ndotnet_diagnostic.CA2.severity = none\n",
            "dotnet_diagnostic.CA2.severity = default\n");

        Assert.Equal(["drops the none setting of CA1", "lifts the none setting of CA2 to default"], signals);
    }

    [Fact]
    public void Compare_reads_a_missing_head_as_an_empty_text_and_a_missing_base_as_an_empty_text()
    {
        Assert.Equal(["drops the none setting of CA1"], Compare("dotnet_diagnostic.CA1.severity = none\n", headText: null));
        Assert.Equal(["raises CA1 to error"], Compare(baseText: null, "dotnet_diagnostic.CA1.severity = error\n"));
    }

    [Fact]
    public void Compare_does_not_name_a_key_an_earlier_file_already_reported()
    {
        HashSet<string> reported = [with(StringComparer.Ordinal)];

        IReadOnlyList<string> first = Compare(baseText: null, "dotnet_diagnostic.CA1.severity = error\n", reported: reported);
        IReadOnlyList<string> second = Compare(baseText: null, "dotnet_diagnostic.CA1.severity = error\n", reported: reported);

        _ = Assert.Single(first);
        Assert.Empty(second);
        Assert.Contains("dotnet_diagnostic.CA1.severity", reported);
    }

    [Theory]
    [InlineData(true, "drops the warning setting of CA1 under error")]
    [InlineData(false, null)]
    public void Compare_counts_a_dropped_warning_only_under_a_global_error(bool everyRule, string? expected)
    {
        IReadOnlyList<string> signals = Compare("dotnet_diagnostic.CA1.severity = warning\n", "is_global = true\n", everyRule);

        Assert.Equal(expected is null ? [] : [expected], signals);
    }

    [Fact]
    public void Compare_never_counts_a_dropped_error_key()
        => Assert.Empty(Compare("dotnet_diagnostic.CA1.severity = error\n", "is_global = true\n", everyRuleIsError: true));

    private static GateSignals.CatalogRule Rule(string id, string? defaultSeverity = null, string? decision = null)
        => new(id, defaultSeverity, decision);

    [Fact]
    public void CatalogRuleSignals_name_the_rules_the_head_adds()
    {
        IReadOnlyList<string> signals = CatalogSignals.CatalogRuleSignals([Rule("A1")], [Rule("A1"), Rule("B1"), Rule("C1")]);

        Assert.Equal(["adds B1", "adds C1"], signals);
    }

    [Fact]
    public void CatalogRuleSignals_of_a_removed_rule_or_an_unchanged_catalog_are_empty()
        => Assert.Empty(CatalogSignals.CatalogRuleSignals([Rule("A1", "warning"), Rule("B1")], [Rule("A1", "warning")]));

    [Fact]
    public void CatalogRuleSignals_name_a_raised_default_severity_and_a_raised_decision()
    {
        IReadOnlyList<string> signals = CatalogSignals.CatalogRuleSignals(
            [Rule("A1", "hidden", "warning")],
            [Rule("A1", "error", "error")]);

        Assert.Equal(
            ["raises the default severity of A1 from hidden to error", "raises the decision of A1 from warning to error"],
            signals);
    }

    [Theory]
    [InlineData("warning", "warning")]
    [InlineData("error", "warning")]
    [InlineData("info", "hidden")]
    [InlineData("warning", null)]
    [InlineData("warning", "default")]
    public void CatalogRuleSignals_of_an_equal_lower_or_unranked_head_severity_are_empty(string? baseSeverity, string? headSeverity)
        => Assert.Empty(CatalogSignals.CatalogRuleSignals([Rule("A1", baseSeverity)], [Rule("A1", headSeverity)]));

    [Theory]
    [InlineData(null, "warning", "raises the default severity of A1 to warning")]
    [InlineData("default", "error", "raises the default severity of A1 to error")]
    public void CatalogRuleSignals_of_an_unranked_base_names_no_base_severity(string? baseSeverity, string headSeverity, string expected)
        => Assert.Equal([expected], CatalogSignals.CatalogRuleSignals([Rule("A1", baseSeverity)], [Rule("A1", headSeverity)]));

    [Theory]
    [InlineData(null, "info")]
    [InlineData(null, "hidden")]
    [InlineData("default", "suggestion")]
    public void CatalogRuleSignals_of_an_unranked_base_and_a_quiet_head_are_empty(string? baseSeverity, string headSeverity)
        => Assert.Empty(CatalogSignals.CatalogRuleSignals([Rule("A1", baseSeverity)], [Rule("A1", headSeverity)]));
}
