using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class RuleCatalogTests
{
    [Fact]
    public void Parse_ReadsFieldsAndText()
    {
        RuleCatalog catalog = RuleCatalog.Parse(/*lang=json,strict*/ """
            {"rules":[{"id":"MA0001","title":"T","description":"D","helpUri":"https://x.test/1",
              "text":{"why":"W","do":"Do it","not":"Not it"}}]}
            """);

        Assert.True(catalog.TryGet("MA0001", out CatalogRule? rule));
        Assert.Equal(new CatalogRule("MA0001", "T", "D", new Uri("https://x.test/1"), "W", "Do it", "Not it"), rule);
    }

    [Fact]
    public void Parse_EmptyStringsBecomeNull()
    {
        RuleCatalog catalog = RuleCatalog.Parse(/*lang=json,strict*/ """
            {"rules":[{"id":"MA0001","title":"T","description":"","helpUri":"",
              "text":{"why":"","do":"","not":""}}]}
            """);

        Assert.True(catalog.TryGet("MA0001", out CatalogRule? rule));
        Assert.Equal("T", rule.Title);
        Assert.Null(rule.Description);
        Assert.Null(rule.HelpUri);
        Assert.Null(rule.Why);
        Assert.Null(rule.Do);
        Assert.Null(rule.Not);
    }

    [Fact]
    public void Parse_RuleWithoutText_HasNullWhyDoNot()
    {
        RuleCatalog catalog = RuleCatalog.Parse(/*lang=json,strict*/ """{"rules":[{"id":"MA0001","title":"T"}]}""");

        Assert.True(catalog.TryGet("MA0001", out CatalogRule? rule));
        Assert.Null(rule.Why);
        Assert.Null(rule.Do);
        Assert.Null(rule.Not);
    }

    [Fact]
    public void TryGet_UnknownId_IsFalse()
    {
        RuleCatalog catalog = RuleCatalog.Parse(/*lang=json,strict*/ """{"rules":[{"id":"MA0001","title":"T"}]}""");

        Assert.False(catalog.TryGet("MA9999", out _));
    }

    [Theory]
    [InlineData("not json {")]
    [InlineData("{}")]
    [InlineData("null")]
    public void Parse_InvalidJsonOrNoRules_Throws(string json) => _ = Assert.Throws<InvalidOperationException>(() => RuleCatalog.Parse(json));

    [Theory]
    [InlineData("error", true)]
    [InlineData("none", false)]
    public void IsGated_FollowsTheDecisionSeverity(string severity, bool expected)
    {
        RuleCatalog catalog = TestRepo.CatalogOf(("MA0001", severity));

        Assert.Equal(expected, catalog.IsGated("MA0001"));
        Assert.True(catalog.TryGet("MA0001", out CatalogRule? rule));
        Assert.Equal(expected, rule.Gated);
    }

    [Fact]
    public void IsGated_UnknownId_IsFalse()
    {
        RuleCatalog catalog = TestRepo.CatalogOf(("MA0001", "error"));

        Assert.False(catalog.IsGated("MA9999"));
    }

    [Fact]
    public void IsGated_RuleWithoutDecision_IsFalse()
    {
        RuleCatalog catalog = RuleCatalog.Parse(/*lang=json,strict*/ """{"rules":[{"id":"MA0001","title":"T"}]}""");

        Assert.False(catalog.IsGated("MA0001"));
    }

    [Theory]
    [InlineData("AD0001")]
    [InlineData("CS8032")]
    [InlineData("CS9057")]
    [InlineData("CS8784")]
    [InlineData("CS8785")]
    public void IsGated_ToolFailureId_IsTrueWhateverTheCatalogSays(string id)
    {
        RuleCatalog catalog = TestRepo.CatalogOf(("MA0001", "error"));

        Assert.True(catalog.IsGated(id));
    }

    [Fact]
    public void Embedded_GatesCa1031()
    {
        Assert.True(EmbeddedRuleCatalog.Value.IsGated("CA1031"));
        Assert.True(EmbeddedRuleCatalog.Value.IsGated("CS8785"));
        Assert.False(EmbeddedRuleCatalog.Value.IsGated("CS0618"));
    }

    [Fact]
    public void Embedded_LoadsAndKnowsARealRule()
    {
        Assert.True(EmbeddedRuleCatalog.Value.TryGet("CA1000", out CatalogRule? rule));
        Assert.Equal("CA1000", rule.Id);
        Assert.False(string.IsNullOrEmpty(rule.Title));
    }
}
