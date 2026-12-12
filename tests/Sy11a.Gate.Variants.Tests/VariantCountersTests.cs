namespace Sy11a.Gate.Variants.Tests;

public sealed class VariantCountersTests
{
    private static readonly string[] _expectedFamilies =
    [
        "accessibility-modifiers",
        "braces",
        "expression-bodies",
        "field-prefix",
        "namespace-style",
        "predefined-types",
        "this-qualification",
        "using-placement",
        "var-vs-explicit",
    ];

    [Fact]
    public void All_HoldsExactlyTheNineFamilies_SortedOrdinal_AndUnique()
    {
        string[] families = [.. VariantCounters.All.Select(static counter => counter.Family)];

        Assert.Equal(_expectedFamilies, families);
        Assert.Equal(families.Order(StringComparer.Ordinal), families, StringComparer.Ordinal);
        Assert.Equal(families.Length, families.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void All_FamiliesAreKebabCase()
        => Assert.All(VariantCounters.All, static counter => Assert.True(IsKebabCase(counter.Family), counter.Family));

    [Fact]
    public void All_VariantsAreNonEmpty_SortedOrdinal_Unique_AndKebabCase()
    {
        foreach (VariantCounter counter in VariantCounters.All)
        {
            IReadOnlyList<string> variants = counter.Variants;

            Assert.NotEmpty(variants);
            Assert.Equal(variants.Order(StringComparer.Ordinal), variants, StringComparer.Ordinal);
            Assert.Equal(variants.Count, variants.Distinct(StringComparer.Ordinal).Count());
            Assert.All(variants, variant => Assert.True(IsKebabCase(variant), $"{counter.Family}: {variant}"));
        }
    }

    [Theory]
    [InlineData("accessibility-modifiers", "IDE0040 RCS1018")]
    [InlineData("braces", "IDE0011 RCS1002 RCS1002FadeOut RCS1004 RCS1004FadeOut")]
    [InlineData("expression-bodies", "RCS1016")]
    [InlineData("field-prefix", "IDE1006")]
    [InlineData("namespace-style", "IDE0161")]
    [InlineData("predefined-types", "RCS1013")]
    [InlineData("this-qualification", "")]
    [InlineData("using-placement", "IDE0065")]
    [InlineData("var-vs-explicit", "IDE0007 IDE0008")]
    public void All_RuleIds_AreAsDocumented(string family, string expected)
    {
        VariantCounter counter = VariantCounters.All.Single(c => string.Equals(c.Family, family, StringComparison.Ordinal));

        Assert.Equal(expected, string.Join(' ', counter.RuleIds));
    }

    private static bool IsKebabCase(string value)
        => value.Split('-').All(static part => part.Length > 0 && part.All(static c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9')));
}
