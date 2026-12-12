namespace Sy11a.Gate.Settings;

// The shared identity of the repository-owned settings file. Keeping the
// file name and schema version here prevents the gates from drifting apart.
public static class SettingsFile
{
    public const string FileName = "sy11a-analyzers.json";

    public const int SchemaVersion = 1;

    // This is the complete table of top-level sections; a later gate adds one line here.
    public static IReadOnlyList<string> KnownSections { get; } =
    [
        "docs", // case 0009: sy11a-docs
        "git", // case 0010: sy11a-git
        "deps", // case 0011: sy11a-deps
        "opsec", // case 0013: sy11a-opsec
    ];
}
