using System.Text.Json;
using System.Text.RegularExpressions;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Rule ids come from <c>catalog/rules.json</c> and the tools' own rule tables. An id may appear in several sources only when all give it the same title.
/// The tables of Sy11a.Test and Sy11a.Lint are internal to those projects (a reference from here would need a
/// production-side InternalsVisibleTo), so their ids are read from the source text: the literal id of each
/// <c>new RuleInfo(...)</c> in the table file. A table file this test does not list fails the test too, so a new
/// table cannot slip past it.
/// </summary>
public sealed partial class RuleIdUniquenessTests
{
    // One line per tool table. Sy11a.Git has no table: each of its rules is scanned in GitRuleDefinitions. Sy11a.Docs's SYD ids live only in its table, not in catalog/rules.json.
    private static readonly string[] _tableFiles =
    [
        "src/Sy11a.Arch/Cli/RuleInfoTable.cs",
        "src/Sy11a.Test/TestRules.cs",
        "src/Sy11a.Lint/Report/BypassRules.cs",
        "src/Sy11a.Docs/Rules/DocsRuleTable.cs",
        "src/Sy11a.Deps/Rules/DepsRuleTable.cs",
    ];

    // Files whose `new RuleInfo(...)` takes the id from a `const string` of the same file (a literal title still follows). The scan resolves the constant.
    private static readonly string[] _constantIdFiles =
    [
        "src/Sy11a.Lint/Report/ReportBuilder.cs",
    ];

    private const string RulesJson = "catalog/rules.json";
    private const string RuleKindsJson = "src/Sy11a.Analyzers/policy/rule-kinds.json";

    // `new RuleInfo(SomeConstant, "title"` (the id is an identifier, not a literal).
    [GeneratedRegex(@"new\s+RuleInfo\(\s*(?:Id\s*:\s*)?(?<name>[A-Z]\w*)\s*,\s*(?:Title\s*:\s*)?""(?<title>(?:[^""\\]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex RuleInfoConstant { get; }

    [GeneratedRegex(@"const\s+string\s+(?<name>\w+)\s*=\s*""(?<value>[^""]+)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex StringConstant { get; }

    // `new RuleInfo(` followed by the id literal and the title literal, each with or without its name. A non-literal id or title is skipped.
    [GeneratedRegex(@"new\s+RuleInfo\(\s*(?:Id\s*:\s*)?""(?<id>[^""]+)""\s*,\s*(?:Title\s*:\s*)?""(?<title>(?:[^""\\]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex RuleInfoLiteral { get; }

    private static string Root => PackedTool.FindRepositoryRoot();

    private static List<(string Source, string Id, string Title)> DefinitionsInRulesJson()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, RulesJson)));
        return [.. document.RootElement.GetProperty("rules").EnumerateArray()
            .Select(rule => (RulesJson, rule.GetProperty("id").GetString()!, rule.GetProperty("title").GetString()!)),];
    }

    private static List<(string Source, string Id, string Title)> DefinitionsInTableFile(string relativePath)
    {
        string text = File.ReadAllText(Path.Combine(Root, relativePath));
        return [.. RuleInfoLiteral.Matches(text)
            .Select(match => (relativePath, match.Groups["id"].Value, Regex.Unescape(match.Groups["title"].Value))),];
    }

    private static List<(string Source, string Id, string Title)> DefinitionsWithConstantIds(string relativePath)
    {
        string text = File.ReadAllText(Path.Combine(Root, relativePath));
        Dictionary<string, string> constants = StringConstant.Matches(text)
            .ToDictionary(match => match.Groups["name"].Value, match => match.Groups["value"].Value, StringComparer.Ordinal);
        return [.. RuleInfoConstant.Matches(text)
            .Select(match => (relativePath, constants[match.Groups["name"].Value], Regex.Unescape(match.Groups["title"].Value))),];
    }

    private static string[] RuleKindIds()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, RuleKindsJson)));
        return [.. document.RootElement.EnumerateArray().Select(rule => rule.GetProperty("id").GetString()!)];
    }

    // The ids that occur more than once in one list.
    internal static string[] Repeated(IEnumerable<string> ids)
    {
        return
        [
        .. ids
            .GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any())
            .Select(group => group.Key)
            .Order(StringComparer.Ordinal),
        ];
    }

    // `private const string RuleId = "SYG...";` and `Title: "..."` in each Sy11a.Git rule file.
    [GeneratedRegex(@"const\s+string\s+RuleId\s*=\s*""(?<id>[^""]+)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GitRuleIdConst { get; }

    [GeneratedRegex(@"\bTitle\s*:\s*""(?<title>(?:[^""\\]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GitRuleTitle { get; }

    private static List<(string Source, string Id, string Title)> GitRuleDefinitions()
    {
        List<(string Source, string Id, string Title)> found = [];
        string directory = Path.Combine(Root, "src", "Sy11a.Git", "Rules");
        foreach (string file in Directory.EnumerateFiles(directory, "*Rule.cs").Order(StringComparer.Ordinal))
        {
            string text = File.ReadAllText(file);
            Match id = GitRuleIdConst.Match(text);
            Match title = GitRuleTitle.Match(text);
            if (id.Success && title.Success)
            {
                found.Add((Path.GetRelativePath(Root, file), id.Groups["id"].Value, Regex.Unescape(title.Groups["title"].Value)));
            }
        }

        return found;
    }

    private static List<(string Source, string Id, string Title)> AllDefinitions()
    {
        List<(string Source, string Id, string Title)> all = DefinitionsInRulesJson();
        all.AddRange(GitRuleDefinitions());
        foreach (string file in _tableFiles)
        {
            all.AddRange(DefinitionsInTableFile(file));
        }

        foreach (string file in _constantIdFiles)
        {
            all.AddRange(DefinitionsWithConstantIds(file));
        }

        return all;
    }

    // An id may be defined by several sources (one rule reported by two engines) only when every source gives it the same title.
    internal static string[] Conflicts(IEnumerable<(string Source, string Id, string Title)> definitions)
    {
        return
        [
        .. definitions
            .GroupBy(definition => definition.Id, StringComparer.Ordinal)
            .Where(group => group.Select(definition => definition.Title).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key} has different titles: {string.Join(" and ", group.Select(definition => $"\"{definition.Title}\" in {definition.Source}"))}"),
        ];
    }

    [Fact]
    public void EveryRuleId_HasOneMeaningAcrossSources()
    {
        string[] conflicts = Conflicts(AllDefinitions());

        Assert.True(conflicts is [], "Rule ids with more than one meaning: " + string.Join("; ", conflicts));
    }

    [Fact]
    public void Conflicts_SameIdWithDifferentTitles_NamesTheIdBothSourcesAndBothTitles()
    {
        string[] conflicts = Conflicts([("a.json", "SYG0001", "EF migration rule"), ("b/Table.cs", "SYG0001", "Branch name rule")]);

        string message = Assert.Single(conflicts);
        Assert.Contains("SYG0001", message, StringComparison.Ordinal);
        Assert.Contains("a.json", message, StringComparison.Ordinal);
        Assert.Contains("b/Table.cs", message, StringComparison.Ordinal);
        Assert.Contains("EF migration rule", message, StringComparison.Ordinal);
        Assert.Contains("Branch name rule", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Conflicts_SameIdWithTheSameTitle_IsNoConflict()
        => Assert.Empty(Conflicts([("a.json", "SYA0101", "Complexity"), ("b/Table.cs", "SYA0101", "Complexity")]));

    [Fact]
    public void Conflicts_TitlesThatDifferOnlyInCase_AreAConflict()
        => Assert.Single(Conflicts([("a", "X1", "Title"), ("b", "X1", "title")]));

    [Fact]
    public void RuleKindsJson_ListsEveryRuleIdOnce()
    {
        string[] ids = RuleKindIds();

        Assert.NotEmpty(ids);
        Assert.True(Repeated(ids) is [], "Rule ids listed more than once in " + RuleKindsJson + ": " + string.Join(", ", Repeated(ids)));
    }

    [Fact]
    public void Repeated_AnIdListedTwice_NamesIt()
        => Assert.Equal<string>(["SYA0101"], Repeated(["SYA0101", "CA1000", "SYA0101"]), StringComparer.Ordinal);

    [Fact]
    public void Repeated_DistinctIds_IsEmpty()
        => Assert.Empty(Repeated(["SYA0101", "CA1000"]));

    [Fact]
    public void EveryConstantIdFile_YieldsAtLeastOneRuleId()
    {
        foreach (string file in _constantIdFiles)
        {
            Assert.True(DefinitionsWithConstantIds(file).Count > 0, $"{file} yields no constant rule id; it moved or the scan no longer matches it.");
        }
    }

    [Fact]
    public void TheConstantScan_ResolvesTheSandboxNoteId()
        => Assert.Contains(DefinitionsWithConstantIds("src/Sy11a.Lint/Report/ReportBuilder.cs"), definition => definition.Id is "SY-SANDBOX");

    [Fact]
    public void EveryListedSource_YieldsAtLeastOneRuleId()
    {
        Assert.NotEmpty(DefinitionsInRulesJson());
        foreach (string file in _tableFiles)
        {
            Assert.True(DefinitionsInTableFile(file).Count > 0, $"{file} yields no rule id; the table moved or the scan no longer matches it.");
        }
    }

    [Fact]
    public void TheGitScan_FindsTheKnownGitRules()
    {
        string[] ids = [.. GitRuleDefinitions().Select(definition => definition.Id)];

        foreach (string expected in new[] { "SYG0101", "SYG0102", "SYG0103", "SYG0104", "SYG0105", "SYG0106", "SYG0107", "SYG0108", "SYG0109", "SYG0110", "SYG0111", "SYG0112", "SYG0113", "SYG0114", "SYG0115", "SYG0116" })
        {
            Assert.Contains(expected, ids, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void TheGitScan_FindsEveryGitRuleFile()
    {
        string directory = Path.Combine(Root, "src", "Sy11a.Git", "Rules");
        int files = Directory.EnumerateFiles(directory, "*Rule.cs").Count(file => GitRuleIdConst.IsMatch(File.ReadAllText(file)));

        Assert.Equal(files, GitRuleDefinitions().Count);
    }

    [Fact]
    public void TheScan_FindsExactlyTheIdsOfTheArchTable()
    {
        string[] scanned = [.. DefinitionsInTableFile("src/Sy11a.Arch/Cli/RuleInfoTable.cs").Select(d => d.Id).Order(StringComparer.Ordinal)];
        string[] actual = [.. RuleInfoTable.Rules.Select(info => info.Id).Order(StringComparer.Ordinal)];

        Assert.Equal(actual, scanned);
    }

    [Fact]
    public void NoOtherProductionFile_DefinesARuleInfoWithALiteralId()
    {
        string srcRoot = Path.Combine(Root, "src");
        HashSet<string> listed = [with(global::System.StringComparer.Ordinal), .. _tableFiles.Concat(_constantIdFiles).Select(file => Path.GetFullPath(Path.Combine(Root, file)))];
        List<string> unlisted = [];
        foreach (string directory in Directory.EnumerateDirectories(srcRoot).Where(directory => IsProductionProject(directory)))
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f)))
            {
                if (!listed.Contains(Path.GetFullPath(file)) && (RuleInfoLiteral.IsMatch(File.ReadAllText(file)) || RuleInfoConstant.IsMatch(File.ReadAllText(file))))
                {
                    unlisted.Add(Path.GetRelativePath(Root, file));
                }
            }
        }

        Assert.True(unlisted is [], "Rule tables not listed in this test (add each to _tableFiles or _constantIdFiles): " + string.Join(", ", unlisted));
    }

    private static bool IsProductionProject(string directory) =>
        !Path.GetFileName(directory).Contains("Tests", StringComparison.Ordinal);

    private static bool IsBuildOutput(string file)
    {
        string separator = Path.DirectorySeparatorChar.ToString();
        return file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
            || file.Contains(separator + "bin" + separator, StringComparison.Ordinal);
    }
}
