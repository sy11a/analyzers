namespace Sy11a.Gate.Tests;

public sealed class RuleCatalogGatedIdTests
{
    [Fact]
    public void TryGetGatedIdIgnoreCase_AnExactMatchOfAGatedRule_GivesItsId()
    {
        RuleCatalog catalog = Catalog(("CA2000", "error"), ("IDE0005_gen", "error"));

        Assert.True(catalog.TryGetGatedIdIgnoreCase("CA2000", out string? id));
        Assert.Equal("CA2000", id);
        Assert.True(catalog.TryGetGatedIdIgnoreCase("IDE0005_gen", out string? mixed));
        Assert.Equal("IDE0005_gen", mixed);
    }

    [Theory]
    [InlineData("ca2000", "CA2000")]
    [InlineData("Ca2000", "CA2000")]
    [InlineData("ide0005_GEN", "IDE0005_gen")]
    [InlineData("IDE0005_GEN", "IDE0005_gen")]
    [InlineData("rcs1002fadeout", "RCS1002FadeOut")]
    public void TryGetGatedIdIgnoreCase_ADifferentCase_GivesTheCatalogSpelling(string written, string spelling)
    {
        RuleCatalog catalog = Catalog(("CA2000", "error"), ("IDE0005_gen", "error"), ("RCS1002FadeOut", "error"));

        Assert.True(catalog.TryGetGatedIdIgnoreCase(written, out string? id));
        Assert.Equal(spelling, id);
    }

    [Theory]
    [InlineData("CA1062")]
    [InlineData("ca1062")]
    [InlineData("CA9999")]
    public void TryGetGatedIdIgnoreCase_AnUngatedOrUnknownRule_IsFalse(string written)
    {
        RuleCatalog catalog = Catalog(("CA2000", "error"), ("CA1062", "none"));

        Assert.False(catalog.TryGetGatedIdIgnoreCase(written, out string? id));
        Assert.Null(id);
    }

    [Theory]
    [InlineData("AD0001", "AD0001")]
    [InlineData("ad0001", "AD0001")]
    [InlineData("cs8032", "CS8032")]
    public void TryGetGatedIdIgnoreCase_AToolFailureRuleNotInTheCatalog_IsGatedUnderItsCanonicalId(string written, string canonical)
    {
        RuleCatalog catalog = Catalog(("CA2000", "error"));

        Assert.True(catalog.TryGetGatedIdIgnoreCase(written, out string? id));
        Assert.Equal(canonical, id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetGatedIdIgnoreCase_TwoIdsThatDifferOnlyInCaseOneGated_DoesNotThrowAndCountsAsGated(bool gatedFirst)
    {
        RuleCatalog catalog = gatedFirst
            ? Catalog(("CA9999", "error"), ("ca9999", "none"))
            : Catalog(("ca9999", "none"), ("CA9999", "error"));

        Assert.True(catalog.TryGetGatedIdIgnoreCase("Ca9999", out string? id));
        Assert.Equal("CA9999", id);
        Assert.True(catalog.IsGated("CA9999"));
        Assert.False(catalog.IsGated("ca9999"));
    }

    private static RuleCatalog Catalog(params (string Id, string Severity)[] rules)
    {
        IEnumerable<string> entries = rules.Select(r => "{\"id\":\"" + r.Id + "\",\"title\":\"t\",\"decision\":{\"severity\":\"" + r.Severity + "\"}}");
        return RuleCatalog.Parse("{\"rules\":[" + string.Join(',', entries) + "]}");
    }
}
