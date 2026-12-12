using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The namespace-pattern grammar of the manifest: exact, trailing <c>.*</c> (itself and below), inner <c>*</c> (one segment).
/// </summary>
public sealed class NamespacePatternTests
{
    private static NamespacePattern Parse(string text)
    {
        Assert.True(NamespacePattern.TryParse(text, out NamespacePattern? pattern), $"'{text}' should parse");
        return Assert.IsType<NamespacePattern>(pattern);
    }

    [Theory]
    [InlineData("Acme.Billing", "Acme.Billing", true)]
    [InlineData("Acme.Billing", "Acme.Billing.Domain", false)]
    [InlineData("Acme.Billing", "Acme", false)]
    [InlineData("Acme.Billing", "Acme.BillingX", false)]
    [InlineData("Acme.Billing", "acme.billing", false)]
    [InlineData("Acme.Billing", "", false)]
    [InlineData("Acme.Billing.*", "Acme.Billing", true)]
    [InlineData("Acme.Billing.*", "Acme.Billing.X", true)]
    [InlineData("Acme.Billing.*", "Acme.Billing.X.Y", true)]
    [InlineData("Acme.Billing.*", "Acme", false)]
    [InlineData("Acme.Billing.*", "Acme.BillingX", false)]
    [InlineData("Acme.Billing.*", "Acme.Other.Billing", false)]
    [InlineData("Acme.*.Domain", "Acme.Billing.Domain", true)]
    [InlineData("Acme.*.Domain", "Acme.Domain", false)]
    [InlineData("Acme.*.Domain", "Acme.A.B.Domain", false)]
    [InlineData("Acme.*.Domain", "Acme.Billing.Domain.Extra", false)]
    [InlineData("Acme.*.Domain", "Other.Billing.Domain", false)]
    [InlineData("*.Domain.*", "Acme.Domain", true)]
    [InlineData("*.Domain.*", "Acme.Domain.Entities", true)]
    [InlineData("*.Domain.*", "Domain", false)]
    [InlineData("*", "Acme", true)]
    [InlineData("*", "Acme.X", false)]
    [InlineData("*", "", false)]
    [InlineData("Acme.*", "Acme", true)]
    public void Matches_FollowsTheGrammar(string pattern, string ns, bool expected)
        => Assert.Equal(expected, Parse(pattern).Matches(ns));

    [Theory]
    [InlineData("A")]
    [InlineData("A.B")]
    [InlineData("A.*")]
    [InlineData("*.A")]
    [InlineData("A.*.B.*")]
    [InlineData("_A.b1")]
    public void TryParse_AcceptsValidPatterns(string text)
        => Assert.Equal(text, Parse(text).Pattern, StringComparer.Ordinal);

    [Theory]
    [InlineData("")]
    [InlineData("A.")]
    [InlineData(".A")]
    [InlineData("A..B")]
    [InlineData("A.**")]
    [InlineData("Acme*")]
    [InlineData("A.B*")]
    [InlineData("1A")]
    [InlineData("A-B")]
    [InlineData("A B")]
    [InlineData("Acme.Dömain")]
    public void TryParse_RejectsInvalidPatterns(string text)
    {
        Assert.False(NamespacePattern.TryParse(text, out NamespacePattern? pattern));
        Assert.Null(pattern);
    }

    [Theory]
    [InlineData("<global>", "", true)]
    [InlineData("<global>", "A", false)]
    [InlineData("<global>", "A.B", false)]
    [InlineData("<global>", "global", false)]
    [InlineData("*", "", false)]
    [InlineData("A.*", "", false)]
    [InlineData("*.A", "", false)]
    [InlineData("A", "", false)]
    public void TryParse_WithAllowGlobal_GlobalMatchesOnlyTheGlobalNamespace(string pattern, string ns, bool expected)
    {
        Assert.True(NamespacePattern.TryParse(pattern, allowGlobal: true, out NamespacePattern? parsed));
        NamespacePattern entry = Assert.IsType<NamespacePattern>(parsed);
        Assert.Equal(expected, entry.Matches(ns));
        Assert.Equal(pattern, entry.Pattern, StringComparer.Ordinal);
        Assert.Equal(pattern is "<global>", entry.IsGlobal);
    }

    [Theory]
    [InlineData("<global>")]
    [InlineData("<Global>")]
    [InlineData("<global>.A")]
    [InlineData("A.<global>")]
    [InlineData("<global")]
    [InlineData("<>")]
    public void TryParse_RejectsGlobalAndItsMalformedForms(string text)
    {
        Assert.False(NamespacePattern.TryParse(text, out NamespacePattern? pattern));
        Assert.Null(pattern);
    }

    [Theory]
    [InlineData("<Global>")]
    [InlineData("<GLOBAL>")]
    [InlineData("<global>.A")]
    [InlineData("A.<global>")]
    [InlineData("<global>.*")]
    [InlineData(" <global>")]
    [InlineData("")]
    public void TryParse_WithAllowGlobal_RejectsMalformedGlobalForms(string text)
    {
        Assert.False(NamespacePattern.TryParse(text, allowGlobal: true, out NamespacePattern? pattern));
        Assert.Null(pattern);
    }

    [Fact]
    public void TryParse_WithAllowGlobal_AcceptsOrdinaryPatternsAsNotGlobal()
    {
        Assert.True(NamespacePattern.TryParse("A.*", allowGlobal: true, out NamespacePattern? pattern));
        Assert.False(Assert.IsType<NamespacePattern>(pattern).IsGlobal);
        Assert.False(Parse("A.*").IsGlobal);
    }

    [Fact]
    public void TryParse_RejectsNull()
    {
        Assert.False(NamespacePattern.TryParse(null, out NamespacePattern? pattern));
        Assert.Null(pattern);
    }
}
