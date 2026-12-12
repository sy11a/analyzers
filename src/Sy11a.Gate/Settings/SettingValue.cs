namespace Sy11a.Gate.Settings;

// One value of one setting, as the loader read it from the repository file.
// The kinds are closed: a setting is an int, a bool, a choice, a path, a list
// of strings, a list of path pairs or a list of allowPaths entries. They are
// records and not a JSON
// document or a reflection-serialised bag, because the gate ships as AOT and
// because a pattern match on the kind is how the typed getters refuse a
// value of the wrong kind (decision 0010 reads strictly: a typo never
// loosens anything silently).
internal abstract record SettingValue
{
    private protected SettingValue()
    {
    }

    internal sealed record Number(int Value) : SettingValue;

    // The value is null when the flag is auto: the setting has no default
    // of its own, and the gate decides the value when the file does not
    // set the key.
    internal sealed record Flag(bool? Value) : SettingValue;

    internal sealed record Choice(string Value) : SettingValue;

    // The value is null when the path is not set; the gate then resolves an
    // automatic value and the report shows the path as "auto".
    internal sealed record FilePath(string? Value) : SettingValue;

    internal sealed record TextList(IReadOnlyList<string> Value) : SettingValue;

    internal sealed record PairList(IReadOnlyList<SettingPathPair> Value) : SettingValue;

    internal sealed record AllowPaths(IReadOnlyList<SettingAllowPath> Value) : SettingValue;
}
