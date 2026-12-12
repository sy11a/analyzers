using Sy11a.Gate;
using Sy11a.Gate.Variants;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #503 (D-11): every rule of the shipped rule-kinds.json that names a house variant has a variant counter or a recorded
/// reason why it has none; and #504 (D-12): the minimum C# versions are plausible.
/// </summary>
public sealed class RuleKindsHouseVariantTests
{
    private const string HouseVariantPrefix = "house variant (";

    [Fact]
    public void EveryRuleThatNamesAHouseVariant_HasACounterFamilyOrARecordedNoCounterReason()
    {
        string[] counted = [.. VariantCounters.All.Select(static c => c.Family)];
        int rules = 0;
        foreach (RuleKindEntry entry in RuleKinds.Embedded.Entries.Where(static e => e.Reason.StartsWith(HouseVariantPrefix, StringComparison.Ordinal)))
        {
            rules++;
            bool hasCounter = entry.Variant is not null && counted.Contains(entry.Variant, StringComparer.Ordinal);
            bool hasReason = entry.Variant is null && entry.NoCounter is not null;
            Assert.True(hasCounter ^ hasReason, entry.Id + ": needs exactly one of a counter family or a noCounter reason (variant " + (entry.Variant ?? "none") + ").");
        }

        Assert.True(rules > 50, "only " + rules.ToString(System.Globalization.CultureInfo.InvariantCulture) + " house-variant rules found.");
    }

    [Fact]
    public void ARuleWithANoCounterReason_NamesNoCounterFamily()
    {
        string[] counted = [.. VariantCounters.All.Select(static c => c.Family)];
        foreach (RuleKindEntry entry in RuleKinds.Embedded.Entries.Where(static e => e.NoCounter is not null))
        {
            string family = entry.Reason[HouseVariantPrefix.Length..entry.Reason.IndexOf(')', StringComparison.Ordinal)];
            Assert.StartsWith(HouseVariantPrefix, entry.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain(family, counted, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void TheMinimumCSharpVersions_AreOnConsistencyRulesAndAreRealLanguageVersions()
    {
        decimal[] real = [1, 2, 3, 4, 5, 6, 7, 7.1m, 7.2m, 7.3m, 8, 9, 10, 11, 12, 13, 14];
        RuleKindEntry[] versioned = [.. RuleKinds.Embedded.Entries.Where(static e => e.MinCSharp is not null)];

        Assert.NotEmpty(versioned);
        Assert.All(versioned, e => Assert.Contains(e.MinCSharp!.Value, real));
        Assert.Contains(versioned, static e => e.Id is "IDE0161" && e.MinCSharp is 10m);
    }
}
