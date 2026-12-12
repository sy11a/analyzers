using System.Text.Json;
using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

// The embedded schema's repositoryPath and SettingsPathRules say the same about a path, in each place a path is
// written: docs.knowledgeRoot, an item of docs.legacyHomes and a member of a docs.duplication.templatedSiblings
// pair; and in the git section: gateSignals.catalog, gateSignals.ruleKinds and an item of gateSignals.globalconfig.
public sealed class SettingsPathAgreementTests
{
    // Each place builds a whole settings file from the quoted path, with "ok" for every other path.
    private static readonly Dictionary<string, Func<string, string>> _places = new(StringComparer.Ordinal)
    {
        ["knowledgeRoot"] = q => InDocs("\"knowledgeRoot\": " + q),
        ["legacyHome"] = q => InDocs("\"legacyHomes\": [\"ok\", " + q + "]"),
        ["siblingFirst"] = q => InDocs("\"duplication\": {\"templatedSiblings\": [[" + q + ", \"ok\"]]}"),
        ["siblingSecond"] = q => InDocs("\"duplication\": {\"templatedSiblings\": [[\"ok\", " + q + "]]}"),
        ["gitCatalog"] = q => InGateSignals("\"catalog\": " + q + ", \"globalconfig\": []"),
        ["gitRuleKinds"] = q => InGateSignals("\"catalog\": \"ok\", \"globalconfig\": [], \"ruleKinds\": " + q),
        ["gitGlobalconfig"] = q => InGateSignals("\"catalog\": \"ok\", \"globalconfig\": [\"ok\", " + q + "]"),
    };

    private static readonly string[] _validPaths =
    [
        "docs",
        "docs/knowledge/index.md",
        "a b/c",
        "x.md",
        ".claude/CLAUDE.md",
        "a..b",
        "a/.b",
        "a\nb",
        "a\n",
        "a",
    ];

    private static readonly string[] _invalidPaths =
    [
        string.Empty,
        "/docs",
        "docs\\x",
        "C:/x",
        "c:x",
        "a//b",
        "a/",
        "./a",
        "a/../b",
        "..",
        ".",
        "a /b",
        "a./b",
        "docs/x.",
        "a ",
        " ",
        ".a./b",
    ];

    private static readonly (string Path, bool Valid)[] _rows =
    [
        .. _validPaths.Select(p => (p, true)),
        .. _invalidPaths.Select(p => (p, false)),
    ];

    public static TheoryData<string, bool> Paths { get; } = [.. _rows.Select(r => (r.Path, r.Valid))];

    public static TheoryData<string, string, bool> PlacedPaths { get; } =
        [.. from place in _places.Keys from row in _rows select (place, row.Path, row.Valid)];

    [Theory]
    [MemberData(nameof(Paths))]
    public void TheLoaderRulesGiveTheExpectedVerdict(string path, bool valid)
        => Assert.Equal(valid, SettingsPathRules.Problem(path) is null);

    [Theory]
    [MemberData(nameof(PlacedPaths))]
    public void TheSchemaAgreesWithTheLoaderRules(string place, string path, bool valid)
    {
        bool loader = SettingsPathRules.Problem(path) is null;
        bool schema = EmbeddedSchema.Passes(_places[place](Quote(path)));

        Assert.True(loader == valid, "the loader rules disagree with the expected verdict");
        Assert.True(schema == valid, valid ? "the schema rejects the path" : "the schema accepts the path");
        Assert.Equal(loader, schema);
    }

    private static string InDocs(string members) => "{\"schemaVersion\": 1, \"docs\": {" + members + "}}";

    private static string InGateSignals(string members)
        => "{\"schemaVersion\": 1, \"git\": {\"gateSignals\": {" + members + "}}}";

    private static string Quote(string text) => JsonSerializer.Serialize(text);
}
