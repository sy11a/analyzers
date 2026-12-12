using Microsoft.CodeAnalysis;

namespace Sy11a.Gate.Variants.Tests;

public sealed class VariantCounterContractTests
{
    public static TheoryData<string> Families
    {
        get
        {
            TheoryData<string> data = [];
            foreach (VariantCounter counter in VariantCounters.All)
            {
                data.Add(counter.Family);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Count_OnAnEmptyTree_HoldsEveryVariantAtZero_SortedOrdinal(string family)
    {
        VariantCounter counter = Find(family);

        IReadOnlyDictionary<string, int> counts = counter.Count(Probe.Parse(string.Empty), TestContext.Current.CancellationToken);

        Assert.Equal(counter.Variants.Order(StringComparer.Ordinal), counts.Keys, StringComparer.Ordinal);
        Assert.All(counts.Values, static value => Assert.Equal(0, value));
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Count_SumsToTheNumberOfSites(string family)
    {
        VariantCounter counter = Find(family);
        SyntaxTree tree = Probe.Parse(Probe.MixedSource);

        IReadOnlyDictionary<string, int> counts = counter.Count(tree, TestContext.Current.CancellationToken);

        int siteCount = counter.Sites(tree, TestContext.Current.CancellationToken).Count();
        Assert.True(siteCount > 0);
        Assert.Equal(siteCount, counts.Values.Sum());
        Assert.Equal(counter.Variants.Order(StringComparer.Ordinal), counts.Keys, StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Sites_AreInSourceOrder_AndUseDeclaredVariants(string family)
    {
        VariantCounter counter = Find(family);

        VariantSite[] sites = [.. counter.Sites(Probe.Parse(Probe.MixedSource), TestContext.Current.CancellationToken)];

        Assert.All(sites, site => Assert.True(counter.Variants.Contains(site.Variant, StringComparer.Ordinal), site.Variant));
        Assert.Equal(sites.Select(static site => site.Span.Start).Order(), sites.Select(static site => site.Span.Start));
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Sites_WithANullTree_ThrowsEagerly_BeforeEnumeration(string family)
    {
        VariantCounter counter = Find(family);

        _ = Assert.Throws<ArgumentNullException>(() => counter.Sites(null!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Count_WithANullTree_Throws(string family)
    {
        VariantCounter counter = Find(family);

        _ = Assert.Throws<ArgumentNullException>(() => counter.Count(null!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Sites_WithACancelledToken_ThrowsOnEnumeration(string family)
    {
        VariantCounter counter = Find(family);
        SyntaxTree tree = Probe.Parse(Probe.MixedSource);
        using CancellationTokenSource source = new();
        source.Cancel();

        IEnumerable<VariantSite> sites = counter.Sites(tree, source.Token);

        _ = Assert.Throws<OperationCanceledException>(() => sites.ToList());
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void Count_WithACancelledToken_Throws(string family)
    {
        VariantCounter counter = Find(family);
        SyntaxTree tree = Probe.Parse(Probe.MixedSource);
        using CancellationTokenSource source = new();
        source.Cancel();

        _ = Assert.Throws<OperationCanceledException>(() => counter.Count(tree, source.Token));
    }

    private static VariantCounter Find(string family)
        => VariantCounters.All.Single(counter => string.Equals(counter.Family, family, StringComparison.Ordinal));
}
