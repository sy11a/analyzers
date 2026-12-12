using System.Globalization;
using System.Reflection;
using Sy11a.Docs.Cli;
using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The <c>docs</c> section of <c>sy11a-analyzers.json</c> (case 0009 R-010, R-011, plan slice 11): every key with its default, range and unit.
/// </summary>
public sealed class DocsSettingsTests
{
    private static readonly string[] _declaredKeys =
    [
        "sessionBudgetBytes.claude",
        "sessionBudgetBytes.opencode",
        "fileLimits.agentsMd.lines",
        "fileLimits.agentsMd.bytes",
        "fileLimits.unscopedRule.bytes",
        "fileLimits.skill.lines",
        "fileLimits.skill.bytes",
        "fileLimits.agent.bytes",
        "fileLimits.handoff.lines",
        "fileLimits.handoff.bytes",
        "claudeMdForm",
        "loadSetParity",
        "backtickPaths",
        "knowledgeRoot",
        "legacyHomes",
        "duplication.minWords",
        "duplication.templatedSiblings",
        "secrets.markerCap",
    ];

    // The range of every integer key, read from the rows of the theory that checks the declaration, so the table stands once.
    public static TheoryData<string, int, int> IntegerRanges
    {
        get
        {
            TheoryData<string, int, int> data = [];
            foreach (InlineDataAttribute row in typeof(DocsSettingsTests).GetMethod(nameof(AnIntegerKeyHasItsDefaultRangeUnitAndLabel))!.GetCustomAttributes<InlineDataAttribute>())
            {
                data.Add((string)row.Data[0]!, (int)row.Data[2]!, (int)row.Data[3]!);
            }

            return data;
        }
    }

    [Fact]
    public void TheSectionIsNamedDocsAndDeclaresExactlyTheKeysOfR011()
    {
        Assert.Equal("docs", DocsSettings.Section.Name);
        Assert.Equal(_declaredKeys.Order(StringComparer.Ordinal), DocsSettings.Section.Keys.Select(k => k.Key).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("sessionBudgetBytes.claude", 32768, 1024, 65536, "bytes", "session budget (claude)")]
    [InlineData("sessionBudgetBytes.opencode", 32768, 1024, 65536, "bytes", "session budget (opencode)")]
    [InlineData("fileLimits.agentsMd.lines", 200, 1, 400, "lines", "AGENTS.md limit (lines)")]
    [InlineData("fileLimits.agentsMd.bytes", 16384, 1, 32768, "bytes", "AGENTS.md limit (bytes)")]
    [InlineData("fileLimits.unscopedRule.bytes", 16384, 1, 32768, "bytes", "unscoped rule limit (bytes)")]
    [InlineData("fileLimits.skill.lines", 500, 1, 500, "lines", "SKILL.md limit (lines)")]
    [InlineData("fileLimits.skill.bytes", 32768, 1, 65536, "bytes", "SKILL.md limit (bytes)")]
    [InlineData("fileLimits.agent.bytes", 16384, 1, 32768, "bytes", "agent body limit (bytes)")]
    [InlineData("fileLimits.handoff.lines", 150, 1, 300, "lines", "handoff limit (lines)")]
    [InlineData("fileLimits.handoff.bytes", 16384, 1, 32768, "bytes", "handoff limit (bytes)")]
    [InlineData("duplication.minWords", 41, 30, 80, "words", "duplication minimum words")]
    [InlineData("secrets.markerCap", 10, 0, 10, "markers", "marker cap")]
    public void AnIntegerKeyHasItsDefaultRangeUnitAndLabel(string key, int defaultValue, int min, int max, string unit, string label)
    {
        IntSetting setting = Assert.IsType<IntSetting>(DocsSettings.Section.Keys.Single(k => k.Key == key));

        Assert.Equal((defaultValue, min, max, unit, label), (setting.Default, setting.Min, setting.Max, setting.Unit, setting.Label));
        Assert.Equal(defaultValue, DocsSettingsKit.Ok(json: null).GetInt(key));
    }

    [Theory]
    [MemberData(nameof(IntegerRanges))]
    public void AnIntegerKeyAcceptsTheEdgesOfItsRange(string key, int min, int max)
    {
        Assert.Equal(min, DocsSettingsKit.Ok(DocsSettingsKit.FileWith(key, Text(min))).GetInt(key));
        Assert.Equal(max, DocsSettingsKit.Ok(DocsSettingsKit.FileWith(key, Text(max))).GetInt(key));
    }

    [Theory]
    [MemberData(nameof(IntegerRanges))]
    public void AnIntegerKeyRefusesOneBelowAndOneAboveItsRangeWithTheJsonPathOfTheKey(string key, int min, int max)
    {
        int below = min - 1;
        int above = max + 1;
        _ = DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith(key, Text(below)), "docs." + key);
        _ = DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith(key, Text(above)), "docs." + key);
    }

    [Fact]
    public void TheSkillLineLimitHasNoCeilingAboveItsDefault()
        => DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith("fileLimits.skill.lines", "501"), "docs.fileLimits.skill.lines", "no ceiling above its default", "R-041");

    [Fact]
    public void TheSkillLineLimitMayGoDown()
    {
        GateSettings settings = DocsSettingsKit.Ok(DocsSettingsKit.FileWith("fileLimits.skill.lines", "300"));

        Assert.Equal(300, settings.GetInt("fileLimits.skill.lines"));
    }

    [Fact]
    public void AnotherCeilingIsNamedAsTheCeilingInTheMessage()
    {
        SettingsError error = DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith("sessionBudgetBytes.claude", "70000"), "docs.sessionBudgetBytes.claude", "65536 is the ceiling");

        Assert.DoesNotContain("no ceiling above", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fileLimits.unscopedRule.lines")]
    [InlineData("fileLimits.agent.lines")]
    public void ABytesOnlyCollectionHasNoLinesKey(string key)
        => DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith(key, "100"), "docs." + key, "unknown");

    [Theory]
    [InlineData("""{"fileLimits": {"unknownCollection": {"lines": 10}}}""", "docs.fileLimits.unknownCollection")]
    [InlineData("""{"noSuchKey": 1}""", "docs.noSuchKey")]
    [InlineData("""{"sessionBudgetBytes": {"gemini": 2000}}""", "docs.sessionBudgetBytes.gemini")]
    [InlineData("""{"sessionBudgetBytes.claude": 2000}""", "docs.sessionBudgetBytes.claude")]
    [InlineData("""{"fileLimits": 5}""", "docs.fileLimits")]
    [InlineData("""{"sessionBudgetBytes": {"claude": "big"}}""", "docs.sessionBudgetBytes.claude")]
    [InlineData("""{"sessionBudgetBytes": {"claude": 2000.5}}""", "docs.sessionBudgetBytes.claude")]
    public void AnUnknownDottedOrMistypedKeyIsRefusedWithItsJsonPath(string docs, string path)
        => DocsSettingsKit.AssertSingleError(DocsSettingsKit.File(docs), path);

    [Theory]
    [InlineData("claudeMdForm", "any", "symlink", "pointer")]
    [InlineData("loadSetParity", "advisory", "block", null)]
    [InlineData("backtickPaths", "advisory", "block", null)]
    public void AChoiceKeyAcceptsEachAllowedValueAndStartsAtTheFirst(string key, string first, string second, string? third)
    {
        Assert.Equal(first, DocsSettingsKit.Ok(json: null).GetChoice(key));
        foreach (string value in new[] { first, second, third }.OfType<string>())
        {
            Assert.Equal(value, DocsSettingsKit.Ok(DocsSettingsKit.FileWith(key, "\"" + value + "\"")).GetChoice(key));
        }
    }

    [Theory]
    [InlineData("claudeMdForm", "\"both\"")]
    [InlineData("claudeMdForm", "\"ANY\"")]
    [InlineData("claudeMdForm", "true")]
    [InlineData("loadSetParity", "\"off\"")]
    [InlineData("loadSetParity", "\"warn\"")]
    [InlineData("backtickPaths", "\"off\"")]
    [InlineData("backtickPaths", "1")]
    public void AChoiceKeyRefusesAnythingElse(string key, string valueJson)
        => DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith(key, valueJson), "docs." + key, "must be one of");

    [Fact]
    public void TheKnowledgeRootIsUnsetByDefaultAndMustExistWhenSet()
    {
        Assert.Null(DocsSettingsKit.Ok(json: null).GetPath("knowledgeRoot"));
        Assert.Equal("docs/reference", DocsSettingsKit.Ok(DocsSettingsKit.FileWith("knowledgeRoot", "\"docs/reference\""), "docs/reference").GetPath("knowledgeRoot"));

        _ = DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith("knowledgeRoot", "\"docs/reference\""), "docs.knowledgeRoot", "existing");
    }

    [Theory]
    [InlineData("\"/etc\"")]
    [InlineData("\"../outside\"")]
    [InlineData("\"docs\\\\reference\"")]
    [InlineData("\"\"")]
    [InlineData("5")]
    public void TheKnowledgeRootMustBeARepositoryRelativePath(string valueJson)
    {
        SettingsError error = DocsSettingsKit.Single(DocsSettingsKit.FileWith("knowledgeRoot", valueJson), "/etc", "../outside", "docs\\reference", string.Empty);

        Assert.Equal("docs.knowledgeRoot", error.Path);
    }

    [Fact]
    public void AnEmptyKnowledgeRootSaysToOmitTheKey()
    {
        SettingsError error = DocsSettingsKit.Single(DocsSettingsKit.FileWith("knowledgeRoot", "\"\""));

        Assert.Equal("docs.knowledgeRoot", error.Path);
        Assert.Contains("the path is empty; omit the key (the default applies)", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[["", "b.md"]]""")]
    [InlineData("""[["a.md", ""]]""")]
    public void AnEmptyTemplatedSiblingPathDoesNotSayToOmitTheKey(string pairsJson)
    {
        SettingsError error = DocsSettingsKit.Single(DocsSettingsKit.FileWith("duplication.templatedSiblings", pairsJson), "a.md", "b.md");

        Assert.Equal("docs.duplication.templatedSiblings", error.Path);
        Assert.Contains("the path is empty", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("omit the key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLegacyHomesStartEmptyAndTakeRepositoryPaths()
    {
        Assert.Empty(DocsSettingsKit.Ok(json: null).GetStrings("legacyHomes"));
        Assert.Equal(["docs/old", "plans"], DocsSettingsKit.Ok(DocsSettingsKit.FileWith("legacyHomes", """["docs/old", "plans"]""")).GetStrings("legacyHomes"));
        _ = DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith("legacyHomes", """["../x"]"""), "docs.legacyHomes");
        _ = DocsSettingsKit.AssertSingleError(DocsSettingsKit.FileWith("legacyHomes", "\"docs/old\""), "docs.legacyHomes");
    }

    [Fact]
    public void TheTemplatedSiblingsStartEmptyAndEachPathMustExist()
    {
        Assert.Empty(DocsSettingsKit.Ok(json: null).GetPathPairs("duplication.templatedSiblings"));

        GateSettings given = DocsSettingsKit.Ok(DocsSettingsKit.FileWith("duplication.templatedSiblings", """[["a.md", "b.md"]]"""), "a.md", "b.md");
        SettingPathPair pair = Assert.Single(given.GetPathPairs("duplication.templatedSiblings"));
        Assert.Equal(("a.md", "b.md"), (pair.First, pair.Second));

        SettingsError missing = DocsSettingsKit.Single(DocsSettingsKit.FileWith("duplication.templatedSiblings", """[["a.md", "b.md"]]"""), "a.md");
        Assert.Equal("docs.duplication.templatedSiblings", missing.Path);
        Assert.Contains("does not exist", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingFileGivesEveryDefaultAndNoDeviation()
        => AssertNoDeviation(DocsSettingsKit.Ok(json: null), isSet: false);

    [Fact]
    public void AValueEqualToItsDefaultIsNoDeviation()
        => AssertNoDeviation(DocsSettingsKit.Ok(DocsSettingsKit.FileWith("sessionBudgetBytes.claude", "32768")), isSet: true);

    [Fact]
    public void RaisingTheClaudeBudgetPrintsTheHeaderLineOfScenarioS3()
    {
        GateSettings settings = DocsSettingsKit.Ok(DocsSettingsKit.FileWith("sessionBudgetBytes.claude", "49152"));

        ReportSetting deviation = Assert.Single(settings.Deviations);
        Assert.Equal(
            ("docs.sessionBudgetBytes.claude", "32768", "49152", "65536", "session budget (claude) 32768 → 49152 bytes"),
            (deviation.Key, deviation.Default, deviation.Value, deviation.Ceiling, deviation.HeaderLine));
    }

    [Theory]
    [InlineData("""{"sessionBudgetBytes": {"opencode": 4096}}""", "session budget (opencode) 32768 → 4096 bytes")]
    [InlineData("""{"fileLimits": {"skill": {"lines": 300}}}""", "SKILL.md limit (lines) 500 → 300 lines")]
    [InlineData("""{"fileLimits": {"handoff": {"bytes": 8192}}}""", "handoff limit (bytes) 16384 → 8192 bytes")]
    [InlineData("""{"claudeMdForm": "symlink"}""", "claude.md form any → symlink")]
    [InlineData("""{"loadSetParity": "block"}""", "load set parity advisory → block")]
    [InlineData("""{"backtickPaths": "block"}""", "backtick paths advisory → block")]
    [InlineData("""{"legacyHomes": ["docs/old", "plans"]}""", "legacy homes [] → [docs/old, plans]")]
    [InlineData("""{"duplication": {"minWords": 60}}""", "duplication minimum words 41 → 60 words")]
    [InlineData("""{"duplication": {"templatedSiblings": [["a.md", "b.md"]]}}""", "templated siblings [] → [a.md ↔ b.md]")]
    [InlineData("""{"secrets": {"markerCap": 0}}""", "marker cap 10 → 0 markers")]
    [InlineData("""{"knowledgeRoot": "docs/okf"}""", "knowledge root auto → docs/okf")]
    public void EachKindOfDeviationHasItsHeaderLine(string docs, string expected)
    {
        GateSettings settings = DocsSettingsKit.Ok(DocsSettingsKit.File(docs), "a.md", "b.md", "docs/okf");

        ReportSetting deviation = Assert.Single(settings.Deviations);
        Assert.Equal(expected, deviation.HeaderLine);
    }

    [Fact]
    public void ChoicesAndListsHaveNoCeiling()
    {
        GateSettings settings = DocsSettingsKit.Ok(DocsSettingsKit.File("""{"claudeMdForm": "pointer", "legacyHomes": ["x"]}"""));

        Assert.All(settings.Deviations, deviation => Assert.Null(deviation.Ceiling));
    }

    [Fact]
    public void DeviationsComeInDeclarationOrder()
    {
        GateSettings settings = DocsSettingsKit.Ok(DocsSettingsKit.File("""{"secrets": {"markerCap": 5}, "claudeMdForm": "pointer", "sessionBudgetBytes": {"opencode": 2000, "claude": 3000}}"""));

        Assert.Equal(
            ["docs.sessionBudgetBytes.claude", "docs.sessionBudgetBytes.opencode", "docs.claudeMdForm", "docs.secrets.markerCap"],
            settings.Deviations.Select(d => d.Key),
            StringComparer.Ordinal);
    }

    [Fact]
    public void AnObjectIsGivenPartByPart()
    {
        GateSettings settings = DocsSettingsKit.Ok(DocsSettingsKit.File("""{"fileLimits": {"agentsMd": {"lines": 150}}}"""));

        Assert.Equal(150, settings.GetInt("fileLimits.agentsMd.lines"));
        Assert.Equal(16384, settings.GetInt("fileLimits.agentsMd.bytes"));
    }

    [Theory]
    [InlineData("""{"docs": {}}""")]
    [InlineData("""{"schemaVersion": 2, "docs": {}}""")]
    [InlineData("""{"schemaVersion": 1, "other": {}}""")]
    [InlineData("""{"schemaVersion": 1, "docs": [],}""")]
    [InlineData("""{"schemaVersion": 1, "docs": {"claudeMdForm": "any", "claudeMdForm": "any"}}""")]
    public void TheEnvelopeIsReadStrictly(string json)
        => Assert.True(DocsSettingsKit.Load(json).IsError);

    [Fact]
    public void AnotherKnownSectionNeedsOnlyToBeAnObject()
    {
        Assert.False(DocsSettingsKit.Load("""{"schemaVersion": 1, "git": {"anything": [1]}}""").IsError);
        Assert.True(DocsSettingsKit.Load("""{"schemaVersion": 1, "git": 5}""").IsError);
    }

    private static void AssertNoDeviation(GateSettings settings, bool isSet)
    {
        Assert.Empty(settings.Deviations);
        Assert.Equal(isSet, settings.IsSet("sessionBudgetBytes.claude"));
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
