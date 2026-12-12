using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

public sealed class SettingsDeclarationTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(25)]
    public void AnIntDefaultOutsideTheRange_IsRefused(int defaultValue)
        => Assert.Throws<ArgumentException>(() => new IntSetting("k", "l", unit: null, defaultValue, min: 10, max: 20));

    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(20)]
    public void AnIntDefaultInsideTheRange_IsAccepted(int defaultValue)
    {
        IntSetting setting = new("k", "l", "u", defaultValue, min: 10, max: 20);

        Assert.Equal([defaultValue, 10, 20], [setting.Default, setting.Min, setting.Max]);
        Assert.Equal("u", setting.Unit);
    }

    [Theory]
    [InlineData("a,b", "c")]
    [InlineData("a,a", "a")]
    public void BadChoiceDeclarations_AreRefused(string values, string defaultValue)
        => Assert.Throws<ArgumentException>(() => new ChoiceSetting("k", "l", values.Split(','), defaultValue));

    [Fact]
    public void EmptyChoiceValues_AreRefused()
        => Assert.Throws<ArgumentException>(() => new ChoiceSetting("k", "l", [], "a"));

    [Fact]
    public void ChoiceValues_AreOrdinalAndCopied()
    {
        List<string> values = ["a", "A"];
        ChoiceSetting setting = new("k", "l", values, "A");

        values.Add("c");

        Assert.Equal(["a", "A"], setting.Values);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("Docs")]
    public void AnUnknownSectionName_IsRefused(string name)
        => Assert.Throws<ArgumentException>(() => new SettingsSection(name, []));

    [Theory]
    [InlineData("docs")]
    [InlineData("git")]
    public void AKnownSectionName_IsAccepted(string name)
        => Assert.Equal(name, new SettingsSection(name, []).Name);

    [Theory]
    [InlineData("a", "a")]
    [InlineData("a", "a.b")]
    [InlineData("a.b", "a")]
    [InlineData("a..b")]
    [InlineData(".a")]
    [InlineData("a.")]
    public void BadKeyLists_AreRefused(params string[] keys)
        => Assert.Throws<ArgumentException>(() => SettingsTestKit.BoolSection(keys));

    [Fact]
    public void KeysThatShareOnlyACharacterPrefix_AreAccepted()
        => Assert.Equal(2, SettingsTestKit.BoolSection(["a", "ab"]).Keys.Count);

    [Fact]
    public void NullKeyListsAndDeclarations_AreRefused()
    {
        _ = Assert.Throws<ArgumentException>(() => new SettingsSection("docs", null!));
        _ = Assert.Throws<ArgumentException>(() => new SettingsSection("docs", [null!]));
    }

    [Theory]
    [InlineData("c")]
    [InlineData("a.b")]
    public void AWholeObjectThatPrefixesNoKey_IsRefused(string whole)
        => Assert.Throws<ArgumentException>(() => SettingsTestKit.BoolSection(["a.b"], [whole]));

    [Fact]
    public void AnEmptyWholeObject_IsRefused()
        => Assert.Throws<ArgumentException>(() => SettingsTestKit.BoolSection(["a.b"], [string.Empty]));

    [Fact]
    public void WholeObjectsThatPrefixAKey_AreAccepted()
    {
        Assert.Equal(["a", "a.b"], SettingsTestKit.BoolSection(["a.b.c"], ["a", "a.b"]).WholeObjects);
        Assert.Empty(SettingsTestKit.BoolSection(["a"]).WholeObjects);
    }

    [Theory]
    [InlineData("")]
    [InlineData("w.zzz")]
    [InlineData("other.k")]
    [InlineData("w")]
    public void BadOptionalMembers_AreRefused(string member)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => OptionalOf(member));

        Assert.Equal("optionalMembers", error.ParamName);
    }

    [Theory]
    [InlineData("w.opt,w.opt")]
    [InlineData(null)]
    public void ANullOrDuplicateOptionalMember_IsRefused(string? members)
    {
        string[] given = members is null ? [null!] : members.Split(',');

        ArgumentException error = Assert.Throws<ArgumentException>(() => OptionalOf(given));

        Assert.Equal("optionalMembers", error.ParamName);
    }

    [Theory]
    [InlineData("w.opt")]
    [InlineData("w.o")]
    [InlineData("w.o.x")]
    public void ALeafOrObjectMemberBelowAWholeObject_IsAccepted(string member)
        => Assert.Equal([member], OptionalOf(member).OptionalMembers);

    [Fact]
    public void TheOptionalMembersDefaultToNone()
        => Assert.Empty(SettingsTestKit.BoolSection(["w.a"], ["w"]).OptionalMembers);

    private static SettingsSection OptionalOf(params string[] members)
        => SettingsTestKit.BoolSection(["other.k", "w.a", "w.opt", "w.o.x"], ["w"], members);

    [Fact]
    public void ANullOrEmptyKeyOrLabel_IsRefusedByTheConstructor()
    {
        _ = Assert.Throws<ArgumentException>(() => new BoolSetting(null!, "l", defaultValue: true));
        _ = Assert.Throws<ArgumentException>(() => new BoolSetting("k", null!, defaultValue: true));
        _ = Assert.Throws<ArgumentException>(() => new BoolSetting(string.Empty, "l", defaultValue: true));
        _ = Assert.Throws<ArgumentException>(() => new BoolSetting("k", string.Empty, defaultValue: true));
    }

    [Fact]
    public void AnObjectInitializer_CannotSetAnEmptyKeyOrLabel()
    {
        _ = Assert.Throws<ArgumentException>(() => new BoolSetting("k", "l", defaultValue: true) { Key = string.Empty });
        _ = Assert.Throws<ArgumentException>(() => new PathSetting("k", "l", mustExist: false) { Label = string.Empty });
    }

    [Fact]
    public void AnObjectInitializer_MayChangeTheUnit()
        => Assert.Equal("bytes", new StringListSetting("k", "l", entriesArePaths: false) { Unit = "bytes" }.Unit);

    [Fact]
    public void TheKindsKeepTheirArguments()
    {
        Assert.True(new PathSetting("k", "l", mustExist: true).MustExist);
        Assert.True(new StringListSetting("k", "l", entriesArePaths: true).EntriesArePaths);
        Assert.Null(new BoolSetting("k", "l", defaultValue: null).Default);
        Assert.Equal("a", new ChoiceSetting("k", "l", ["a"], "a").Default);
    }
}
