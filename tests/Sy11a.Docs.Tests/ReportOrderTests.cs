using System.Text.Json;
using Sy11a.Docs.Rules;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The report of a run with findings of several rules, end to end (issue 715, case 0009 R-002): the rules list of the SARIF holds the rules of
/// the results and no others, in table order, with their why/do/not, and the results follow the order of rule id, path, line and column.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class ReportOrderTests
{
    // The rules ran in the order SYD0001, SYD0005, SYD0007, SYD0003 and the levels in the order "", "a", "a-b", "z", while the reference orders
    // by rule id and then by path ('-' sorts before '/'). The file order of the fixture is neither: an unsorted list, or a rules list in the
    // order the rules ran, differs from the expected ones. The table order equals the ordinal id order, so a rules list built from the sorted
    // findings cannot be told apart from DocsRuleTable.For. Every finding is on line 1 and Results() has no column: the line and column
    // tie-breaks are pinned by FindingOrderTests in SmallTests.
    private static readonly string[] _expectedResults =
    [
        "SYD0001 z/CLAUDE.md 1",
        "SYD0003 AGENTS.md 1",
        "SYD0005 a-b/AGENTS.md 1",
        "SYD0005 a/AGENTS.md 1",
        "SYD0007 opencode.json 1",
    ];

    // The root AGENTS.md is 1,109 bytes, over the Claude Code budget of 1,024 bytes the settings give and within the default one of opencode.
    private static string RootAgents => "AGENTS.md=# Agents\n" + string.Concat(Enumerable.Repeat(new string('a', 99) + "\n", 11));

    [Fact]
    public async Task TheReportNamesExactlyTheRulesOfTheResultsInTableOrderAndSortsTheResultsAsync()
    {
        string[] files =
        [
            "z/CLAUDE.md=# Claude\n",
            "z/AGENTS.md=# Agents\n",
            "opencode.json={\"instructions\": [\"docs/none/*.md\"]}",
            "a-b/AGENTS.md=@gone.md\n",
            "a/AGENTS.md=@gone.md\n",
            RootAgents,
        ];
        const string settings = """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 1024}}}""";

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files, links: null, settings);

        outcome.Run.AssertExit(1);
        Assert.Equal(_expectedResults, outcome.Results(), StringComparer.Ordinal);
        string[] expectedRules = ["SYD0001", "SYD0003", "SYD0005", "SYD0007"];
        JsonElement[] rules = [.. DocsRun.Rules(outcome.Sarif).EnumerateArray()];
        Assert.Equal(expectedRules, rules.Select(rule => rule.GetProperty("id").GetString()), StringComparer.Ordinal);
        Assert.All(rules, rule => DocsRun.AssertRuleText(rule, DocsRuleTable.All.Single(candidate => string.Equals(candidate.Id, rule.GetProperty("id").GetString(), StringComparison.Ordinal))));
    }
}
