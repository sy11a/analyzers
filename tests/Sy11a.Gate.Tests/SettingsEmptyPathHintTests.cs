using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

// The hint "omit the key (the default applies)" on an empty path shows only for a key the file may leave out: a
// key outside any whole object, an optional member, or the only declared key at or below an optional member.
public sealed class SettingsEmptyPathHintTests
{
    private const string EmptyMessage = "the path is empty";
    private const string Hint = "omit the key";

    private static SettingsSection Section(string[] pathKeys, string[]? wholeObjects = null, string[]? optionalMembers = null)
    {
        List<SettingDeclaration> keys = [.. pathKeys.Select(key => (SettingDeclaration)new PathSetting(key, key, mustExist: false))];
        keys.Add(new BoolSetting("w.a", "w.a", defaultValue: false));
        return new("docs", keys, wholeObjects, optionalMembers);
    }

    private static SettingsError EmptyPathError(SettingsSection section, string members, string errorPath)
    {
        SettingsLoadResult result = SettingsLoader.Load(new FakeSettingsRepository(SettingsTestKit.Docs(members)), section);
        Assert.True(result.IsError);
        return Assert.Single(result.Errors, e => string.Equals(e.Path, errorPath, StringComparison.Ordinal));
    }

    [Fact]
    public void AnEmptySingleKeyOutsideAnyWholeObjectGetsTheHint()
    {
        SettingsError error = EmptyPathError(Section(["freePath"]), "\"freePath\": \"\"", "docs.freePath");

        Assert.Contains(EmptyMessage + "; " + Hint, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyKeyUnderANonOptionalWholeObjectGetsNoHint()
    {
        SettingsError error = EmptyPathError(Section(["w.p"], ["w"]), "\"w\": {\"a\": true, \"p\": \"\"}", "docs.w.p");

        Assert.Contains(EmptyMessage, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Hint, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyKeyBesideASiblingUnderAnOptionalMemberGetsNoHint()
    {
        SettingsSection section = Section(["w.o.p", "w.o.q"], ["w"], ["w.o"]);

        SettingsError error = EmptyPathError(section, "\"w\": {\"a\": true, \"o\": {\"p\": \"\", \"q\": \"ok\"}}", "docs.w.o.p");

        Assert.Contains(EmptyMessage, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Hint, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptySoleKeyUnderAnOptionalMemberGetsTheHint()
    {
        SettingsSection section = Section(["w.o.p"], ["w"], ["w.o"]);

        SettingsError error = EmptyPathError(section, "\"w\": {\"a\": true, \"o\": {\"p\": \"\"}}", "docs.w.o.p");

        Assert.Contains(EmptyMessage + "; " + Hint, error.Message, StringComparison.Ordinal);
    }
}
