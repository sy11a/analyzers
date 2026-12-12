using System.Globalization;
using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

internal static class SettingsTestKit
{
    public static IntSetting ClaudeBudget { get; } =
        new("sessionBudgetBytes.claude", "session budget (claude)", "bytes", defaultValue: 32768, min: 1024, max: 65536);

    // A section with one key of every kind, nested keys, a whole object and an int whose ceiling is its default.
    public static SettingsSection DocsSection()
    {
        return new(
        "docs",
        [
            ClaudeBudget,
            new IntSetting("sessionBudgetBytes.opencode", "session budget (opencode)", unit: "bytes", defaultValue: 20000, min: 1024, max: 40000),
            new IntSetting("limits.agentsMd.lines", "agents lines", unit: null, defaultValue: 200, min: 10, max: 400),
            new IntSetting("limits.agentsMd.bytes", "agents bytes", unit: "bytes", defaultValue: 8000, min: 100, max: 16000),
            new IntSetting("skillMdLines", "skill lines", unit: "lines", defaultValue: 500, min: 10, max: 500),
            new BoolSetting("strict", "strict", defaultValue: false),
            new BoolSetting("autoFlag", "auto flag", defaultValue: null),
            new ChoiceSetting("mode", "mode", ["warn", "block"], "warn"),
            new PathSetting("knowledgeRoot", "knowledge root", mustExist: true),
            new PathSetting("freePath", "free path", mustExist: false),
            new StringListSetting("ignore", "ignore", entriesArePaths: false),
            new StringListSetting("extraPaths", "extra paths", entriesArePaths: true),
            new PathPairListSetting("pairs", "pairs"),
        ],
        ["limits.agentsMd"]);
    }

    // The paths the fake repository holds unless a test says otherwise.
    private static readonly string[] _standardPaths = ["a", "a/b", "x", "kb"];

    public static SettingsLoadResult Load(string? json, params string[] existing)
        => SettingsLoader.Load(new FakeSettingsRepository(json, existing.Length is 0 ? _standardPaths : existing), DocsSection());

    public static GateSettings Ok(string json, params string[] existing)
    {
        SettingsLoadResult result = Load(json, existing);
        Assert.False(result.IsError, string.Join("; ", result.Errors.Select(e => e.Path + ": " + e.Message)));
        return result.Settings!;
    }

    public static SettingsError Single(string json, params string[] existing)
    {
        SettingsLoadResult result = Load(json, existing);
        Assert.True(result.IsError);
        Assert.Null(result.Settings);
        return Assert.Single(result.Errors);
    }

    public static void AssertSingleError(SettingsLoadResult result, string path, string messagePart)
    {
        SettingsError error = Assert.Single(result.Errors);
        Assert.Equal(path, error.Path);
        Assert.Contains(messagePart, error.Message, StringComparison.Ordinal);
    }

    // A file whose "docs" section holds the given members.
    public static string Docs(string members) => "{\"schemaVersion\": 1, \"docs\": {" + members + "}}";

    // The effective value of a key, rendered as text, through the getter that the name selects.
    public static string Describe(GateSettings settings, string getter, string key)
    {
        return getter switch
        {
            "int" => settings.GetInt(key).ToString(CultureInfo.InvariantCulture),
            "bool" => settings.GetBool(key)?.ToString(CultureInfo.InvariantCulture) ?? "null",
            "choice" => settings.GetChoice(key),
            "path" => settings.GetPath(key) ?? "null",
            "strings" => string.Join(',', settings.GetStrings(key)),
            "pairs" => string.Join(';', settings.GetPathPairs(key).Select(p => p.First + ">" + p.Second)),
            "isset" => settings.IsSet(key).ToString(CultureInfo.InvariantCulture),
            _ => throw new ArgumentException("unknown getter " + getter, nameof(getter)),
        };
    }

    // A section of bool settings with the given keys, for the declaration checks.
    public static SettingsSection BoolSection(string[] keys, string[]? wholeObjects = null, string[]? optionalMembers = null)
        => new("docs", keys.Select(key => (SettingDeclaration)new BoolSetting(key, key, defaultValue: false)).ToArray(), wholeObjects, optionalMembers);

    // A section with a whole object "w" (leaves w.a, w.b, w.opt, w.o.x, w.o.y) whose members "w.opt" and "w.o" are optional.
    public static SettingsSection OptionalSection()
        => BoolSection(["other.k", "w.a", "w.b", "w.opt", "w.o.x", "w.o.y"], ["w"], ["w.opt", "w.o"]);

    public static SettingsLoadResult LoadOptional(string members)
        => SettingsLoader.Load(new FakeSettingsRepository(Docs(members)), OptionalSection());

    public static SettingsLoadResult LoadFromDisk(Action<TempDirectory> arrange)
    {
        using TempDirectory root = new();
        arrange(root);
        return SettingsLoader.Load(root.Path, DocsSection());
    }

    // The rows of a theory, one per line, the fields split by "~>". "\n" in a field is a line break.
    private static IEnumerable<string[]> Table(string table, int arity)
    {
        foreach (string line in table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] fields = line.Split("~>", StringSplitOptions.TrimEntries);
            Assert.Equal(arity, fields.Length);
            yield return fields.Select(field => field.Replace("\\n", "\n", StringComparison.Ordinal)).ToArray();
        }
    }

    public static IEnumerable<TheoryDataRow<string>> Rows1(string table)
        => Table(table, 1).Select(f => new TheoryDataRow<string>(f[0]) { TestDisplayName = f[0] });

    public static IEnumerable<TheoryDataRow<string, string>> Rows2(string table)
        => Table(table, 2).Select(f => new TheoryDataRow<string, string>(f[0], f[1]) { TestDisplayName = string.Join(" ~> ", f) });

    public static IEnumerable<TheoryDataRow<string, string, string>> Rows3(string table)
        => Table(table, 3).Select(f => new TheoryDataRow<string, string, string>(f[0], f[1], f[2]) { TestDisplayName = string.Join(" ~> ", f) });

    public static IEnumerable<TheoryDataRow<string, string, string, string>> Rows4(string table)
        => Table(table, 4).Select(f => new TheoryDataRow<string, string, string, string>(f[0], f[1], f[2], f[3]) { TestDisplayName = string.Join(" ~> ", f) });

    public static string Paths(SettingsLoadResult result) => string.Join(',', result.Errors.Select(e => e.Path));

    // Rows "key ~> v1 ;; v2": one row (key, value) per value.
    public static IEnumerable<TheoryDataRow<string, string>> ExpandedRows(string table)
        => Table(table, 2).SelectMany(f => f[1].Split(";;", StringSplitOptions.TrimEntries).Select(value => new TheoryDataRow<string, string>(f[0], value) { TestDisplayName = f[0] + " ~> " + value }));
}
