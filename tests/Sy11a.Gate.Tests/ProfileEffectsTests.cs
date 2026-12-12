using Sy11a.Gate.Workspace;

namespace Sy11a.Gate.Tests;

public sealed class ProfileEffectsTests
{
    private static readonly RuleKinds _kinds = EffectKinds.Kinds;

    [Theory]
    [InlineData("CA1010", true)]
    [InlineData("IDE0008", true)]
    [InlineData("CA2100", false)]
    [InlineData("CA9999", false)]
    [InlineData("ca1010", false)]
    [InlineData("", false)]
    public void IsWarning_IsTrueOnlyForAListedIdWithWarnEffect(string ruleId, bool expected)
        => Assert.Equal(expected, ProfileEffects.IsWarning(ruleId, _kinds));

    [Fact]
    public void TakeWarnings_MovesTheWarnIdsOut_KeepingTheOrderOfBothLists()
    {
        List<(string Id, int Line)> failing = [("IDE0008", 1), ("CA2100", 2), ("CA9999", 3), ("CA1010", 4), ("CA2100", 5), ("IDE0008", 6)];

        IReadOnlyList<(string Id, int Line)> warnings = ProfileEffects.TakeWarnings(failing, static f => f.Id, _kinds);

        Assert.Equal([("IDE0008", 1), ("CA1010", 4), ("IDE0008", 6)], warnings);
        Assert.Equal([("CA2100", 2), ("CA9999", 3), ("CA2100", 5)], failing);
    }

    [Fact]
    public void TakeWarnings_WithNoWarnId_ReturnsEmptyAndLeavesTheListAlone()
    {
        List<string> failing = ["CA2100", "CA9999"];

        IReadOnlyList<string> warnings = ProfileEffects.TakeWarnings(failing, static f => f, _kinds);

        Assert.Empty(warnings);
        Assert.Equal(["CA2100", "CA9999"], failing);
    }

    [Fact]
    public void TakeWarnings_WithOnlyWarnIds_EmptiesTheList()
    {
        List<string> failing = ["CA1010", "IDE0008"];

        IReadOnlyList<string> warnings = ProfileEffects.TakeWarnings(failing, static f => f, _kinds);

        Assert.Equal(["CA1010", "IDE0008"], warnings);
        Assert.Empty(failing);
    }

    [Theory]
    [InlineData("IDE0008", "consistency")]
    [InlineData("CA1010", "quality")]
    [InlineData("CA9999", "quality")]
    public void MarkWarning_SetsTheKindOfTheEntryAndEffectWarn_AndKeepsTheRest(string ruleId, string kind)
    {
        ProfileFinding finding = Finding(ruleId) with { Symbol = "M:N.T.M", BodyHash = "sha256:00" };

        ProfileFinding marked = ProfileEffects.MarkWarning(finding, _kinds);

        Assert.Equal(finding with { Kind = kind, Effect = "warn" }, marked);
    }

    [Fact]
    public void MarkUnknown_AnIdWithNoKind_IsTaggedUnknownAndBlock()
    {
        ProfileFinding finding = Finding("CA9999");

        ProfileFinding marked = ProfileEffects.MarkUnknown(finding, _kinds);

        Assert.Equal(finding with { Kind = "unknown", Effect = "block" }, marked);
    }

    [Theory]
    [InlineData("CA2100")]
    [InlineData("CA1010")]
    [InlineData("IDE0008")]
    public void MarkUnknown_AListedId_IsReturnedUntouched(string ruleId)
    {
        ProfileFinding finding = Finding(ruleId);

        ProfileFinding marked = ProfileEffects.MarkUnknown(finding, _kinds);

        Assert.Same(finding, marked);
        Assert.Null(marked.Kind);
        Assert.Null(marked.Effect);
    }

    // The premise of SYG0106's rule-kinds signal (0010 spec C-6): an id with no entry in the rule-kinds file is an unknown rule, and an
    // unknown rule blocks. So removing a warn entry makes the rule stricter, and adding a block entry does not. If this default
    // changes, RuleKindsSignals.Compare in Sy11a.Git no longer says what makes the gate stricter.
    [Fact]
    public void Syg0106Premise_AnIdWithNoRuleKindsEntry_IsUnknownAndBlocks_SoDroppingAWarnEntryTightensTheGate()
    {
        const string other = /*lang=json,strict*/ """{"id":"CA2100","kind":"quality","effect":"block","variant":null,"reason":"r"}""";
        const string warnEntry = /*lang=json,strict*/ """{"id":"CA9999","kind":"quality","effect":"warn","variant":null,"reason":"r"}""";
        RuleKinds withEntry = RuleKinds.Parse("[" + other + "," + warnEntry + "]");
        RuleKinds withoutEntry = RuleKinds.Parse("[" + other + "]");
        ProfileFinding finding = Finding("CA9999");
        List<string> failingWith = ["CA9999"];
        List<string> failingWithout = ["CA9999"];

        IReadOnlyList<string> warnedWith = ProfileEffects.TakeWarnings(failingWith, static f => f, withEntry);
        IReadOnlyList<string> warnedWithout = ProfileEffects.TakeWarnings(failingWithout, static f => f, withoutEntry);

        Assert.Equal(["CA9999"], warnedWith);
        Assert.Empty(failingWith);
        Assert.Empty(warnedWithout);
        Assert.Equal(["CA9999"], failingWithout);
        Assert.Equal(finding with { Kind = "unknown", Effect = "block" }, ProfileEffects.MarkUnknown(finding, withoutEntry));
    }

    [Fact]
    public void IsWarning_NullArguments_Throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.IsWarning(null!, _kinds));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.IsWarning("CA2100", null!));
    }

    [Fact]
    public void TakeWarnings_NullArguments_Throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.TakeWarnings<string>(null!, static f => f, _kinds));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.TakeWarnings<string>([], null!, _kinds));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.TakeWarnings<string>([], static f => f, null!));
    }

    [Fact]
    public void MarkWarningAndMarkUnknown_NullArguments_Throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.MarkWarning(null!, _kinds));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.MarkWarning(Finding("CA2100"), null!));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.MarkUnknown(null!, _kinds));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileEffects.MarkUnknown(Finding("CA2100"), null!));
    }

    private static ProfileFinding Finding(string ruleId) => new(ruleId, "error", "msg", "A.cs", 3, 1, 3, 2);
}
