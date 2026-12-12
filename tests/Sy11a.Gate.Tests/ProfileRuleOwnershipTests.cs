using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class ProfileRuleOwnershipTests
{
    private static readonly string[] _expectedIds =
    [
        "SYA0001", "SYA0002", "SYA0005",
        "SYA0101", "SYA0102", "SYA0103", "SYA0104", "SYA0107",
        "SYA1001", "SYA1002", "SYA1003", "SYA1004",
        "SYA1101", "SYA1102", "SYA1103",
        "SYA1201",
    ];

    public static TheoryData<string> ArchOwned()
    {
        TheoryData<string> data = [];
        foreach (string id in _expectedIds)
        {
            data.Add(id);
        }

        return data;
    }

    [Fact]
    public void ArchOwnedIds_AreExactlyTheListedIds()
        => Assert.True(_expectedIds.SequenceEqual(ProfileRuleOwnership.ArchOwnedIds, StringComparer.Ordinal));

    [Fact]
    public void ArchOwnedIds_AreSortedOrdinalWithoutDuplicates()
    {
        string[] ids = [.. ProfileRuleOwnership.ArchOwnedIds];

        Assert.True(ids.Order(StringComparer.Ordinal).SequenceEqual(ids, StringComparer.Ordinal));
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(ArchOwned))]
    public void IsArchOwned_ForEveryListedId_IsTrue(string ruleId)
        => Assert.True(ProfileRuleOwnership.IsArchOwned(ruleId));

    [Theory]
    [InlineData("SYA0003")]
    [InlineData("SYA0004")]
    [InlineData("SYA0105")]
    [InlineData("SYA0106")]
    [InlineData("SYA0201")]
    [InlineData("SYA0202")]
    [InlineData("SYA0203")]
    [InlineData("SYA0204")]
    [InlineData("SYA0205")]
    [InlineData("SYA0901")]
    [InlineData("SYA1000")]
    [InlineData("SYA1999")]
    [InlineData("SYA0100")]
    [InlineData("SYA0108")]
    [InlineData("SYA0999")]
    [InlineData("SYA2001")]
    [InlineData("SY-SUPPRESS")]
    [InlineData("CA2000")]
    [InlineData("CA1822")]
    [InlineData("sya0001")]
    [InlineData("SYA1٠٠٢")]
    [InlineData("SYA10021")]
    [InlineData("SYA100")]
    [InlineData("SYA10A2")]
    [InlineData(" SYA0001")]
    [InlineData("")]
    public void IsArchOwned_ForBuildTimeOnlyAndEveryOtherId_IsFalse(string ruleId)
        => Assert.False(ProfileRuleOwnership.IsArchOwned(ruleId));

    [Fact]
    public void IsArchOwned_ForNull_Throws()
        => Assert.Throws<ArgumentNullException>(() => ProfileRuleOwnership.IsArchOwned(null!));
}
