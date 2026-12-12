using System.Text.Json;
using System.Text.RegularExpressions;
using Sy11a.Arch.Catalog;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The catalog's self-test (0005 R-070, plan step 3 Q4): the entries embedded in the tool load with no error, and every reference they make
/// (rule IDs, templates, other entries) resolves. A template resolves to its directory under <c>src/Sy11a.Templates/content/</c>. The rule IDs are read from <c>catalog/rules.json</c> and <c>RuleInfoTable</c> at test time, with no copied list.
/// </summary>
public sealed partial class CatalogIntegrityTests
{
    private static readonly string[] _shippedIds =
    [
        "aggregate",
        "consolidate-duplicate",
        "extract-class",
        "extract-method",
        "replace-inheritance-with-delegation",
        "value-object",
    ];

    [GeneratedRegex(@"\bCA\d{4}\b", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CaCode { get; }

    private static CatalogLoadResult Loaded()
    {
        CatalogLoadResult result = CatalogLoader.LoadEmbedded();
        Assert.Empty(result.Errors);
        return result;
    }

    // The integrity check's rule-ID lookup: a rule is known when `catalog/rules.json` or `RuleInfoTable` lists it.
    internal static bool IsKnownRule(string id) => KnownRules().Contains(id);

    private static HashSet<string> KnownRules()
    {
        string path = Path.Combine(PackedTool.FindRepositoryRoot(), "catalog", "rules.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        HashSet<string> known = [with(StringComparer.Ordinal)];
        foreach (JsonElement rule in document.RootElement.GetProperty("rules").EnumerateArray())
        {
            _ = known.Add(rule.GetProperty("id").GetString()!);
        }

        foreach (RuleInfo info in RuleInfoTable.Rules)
        {
            _ = known.Add(info.Id);
        }

        return known;
    }

    [Fact]
    public void EveryShippedEntryLoadsWithNoErrorAndTheIdsAreTheSixApprovedOnes()
    {
        CatalogLoadResult result = CatalogLoader.LoadEmbedded();

        Assert.Empty(result.Errors);
        Assert.Equal<string>(_shippedIds, [.. result.Entries.Select(e => e.Id)], StringComparer.Ordinal);
    }

    [Fact]
    public void EverySmellRuleAndEveryMetricConditionIsAKnownRule()
    {
        CatalogLoadResult result = Loaded();

        foreach (CatalogEntry entry in result.Entries)
        {
            IEnumerable<string> smellRules = entry.Smells.OfType<CatalogSmell.ByRule>().Select(s => s.Rule);
            IEnumerable<string> metricRules = entry.AppliesWhen.Concat(entry.AvoidWhen).OfType<CatalogCondition.MetricAtOrOver>().Select(c => c.Rule);
            foreach (string rule in smellRules.Concat(metricRules))
            {
                Assert.True(IsKnownRule(rule), entry.Id + ": unknown rule " + rule);
            }
        }
    }

    [Fact]
    public void TheRuleLookupKnowsSya1201FromTheRuleInfoTableAndRejectsSya0199()
    {
        Assert.True(IsKnownRule("SYA1201"));
        Assert.False(IsKnownRule("SYA0199"));
    }

    // The step 3 exit criterion (plan, Q4), changed by step 5: a `template` resolves when `src/Sy11a.Templates/content/<template>/`
    // exists and holds the template's `.template.config/template.json`.
    [Fact]
    public void EveryTemplateDirectoryExistsInSy11aTemplates()
    {
        CatalogLoadResult result = Loaded();
        string content = Path.Combine(PackedTool.FindRepositoryRoot(), "src", "Sy11a.Templates", "content");

        foreach (CatalogEntry entry in result.Entries)
        {
            if (entry.Template is not { } template)
            {
                continue;
            }

            string directory = Path.Combine(content, template);
            Assert.True(Directory.Exists(directory), entry.Id + ": no template directory " + directory);
            Assert.True(File.Exists(Path.Combine(directory, ".template.config", "template.json")), entry.Id + ": " + template + " has no .template.config/template.json");
        }
    }

    [Fact]
    public void EveryPatternEntryNamesATemplate()
    {
        CatalogLoadResult result = Loaded();

        CatalogEntry[] patterns = [.. result.Entries.Where(e => e.Kind is CatalogKind.Pattern)];
        Assert.Equal<string>(["aggregate", "value-object"], [.. patterns.Select(e => e.Id)], StringComparer.Ordinal);
        Assert.All(patterns, entry => Assert.False(string.IsNullOrEmpty(entry.Template), entry.Id + " names no template"));
    }

    [Fact]
    public void EveryConflictsWithTargetExists()
    {
        CatalogLoadResult result = Loaded();

        HashSet<string> ids = [with(global::System.StringComparer.Ordinal), .. result.Entries.Select(e => e.Id)];
        foreach (CatalogEntry entry in result.Entries)
        {
            Assert.All(entry.ConflictsWith, target => Assert.True(ids.Contains(target), entry.Id + " conflicts with unknown " + target));
        }
    }

    [Fact]
    public void NoEntryTextContainsACaCode()
    {
        CatalogLoadResult result = Loaded();

        foreach (CatalogEntry entry in result.Entries)
        {
            string text = string.Join("\n", [entry.Text.Why, entry.Text.Do, entry.Text.Not, entry.Source.Name, .. entry.Steps.Select(step => StepText(step))]);
            Assert.False(CaCode.IsMatch(text), entry.Id + " mentions a CA code");
        }
    }

    private static string StepText(CatalogStep step)
    {
        return step switch
        {
            CatalogStep.Mechanical mechanical => mechanical.Provider,
            CatalogStep.Worker worker => worker.Intent,
            _ => string.Empty,
        };
    }
}
