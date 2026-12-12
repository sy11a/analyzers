namespace Sy11a.Gate.Settings;

// The default list is empty. Entries are globs, or repository-relative paths
// whose existence is left to the gate when EntriesArePaths is true.
public sealed class StringListSetting : SettingDeclaration
{
    public StringListSetting(string key, string label, bool entriesArePaths)
        : base(key, label, unit: null)
        => EntriesArePaths = entriesArePaths;

    public bool EntriesArePaths { get; }
}
