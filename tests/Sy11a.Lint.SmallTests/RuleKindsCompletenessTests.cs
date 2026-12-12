using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// 0006 R-043, plan-step4 item 3: every ID a profile run can report has a kind in the package's rule-kinds.json. The
/// package build's SY-NOKIND only sees the per-rule severity lines; the rules raised by the bulk key are checked here,
/// against the catalog, with the IDs that are not in the catalog (arch-owned, bypass, tool failure).
/// </summary>
public sealed class RuleKindsCompletenessTests
{
    // Ruling 6 of plan-step4: a new suppression or bypass on a changed line blocks.
    private static readonly string[] _bypassIds = ["SY-BUILDPROP", "SY-GENERATED", "SY-NOWARN", "SY-PRAGMA", "SY-SEVERITY", "SY-SUPPRESS"];

    [Fact]
    public void EveryCatalogRuleAtError_HasAKind()
    {
        string[] gated = CatalogIdsAtError();

        Assert.True(gated.Length > 800, "the catalog read gave only " + gated.Length.ToString(CultureInfo.InvariantCulture) + " rules at error.");
        AssertEveryIdHasAKind(gated);
    }

    [Fact]
    public void EveryArchOwnedId_HasAKind() => AssertEveryIdHasAKind(ProfileRuleOwnership.ArchOwnedIds);

    [Fact]
    public void EveryToolFailureId_HasAKind() => AssertEveryIdHasAKind(ToolFailureRules.Ids);

    [Fact]
    public void EveryBypassId_IsABypassRuleAndHasAKind()
    {
        foreach (string id in _bypassIds)
        {
            Assert.True(BypassRules.TryGet(id, out _), id + " is not in BypassRules.");
        }

        AssertEveryIdHasAKind([.. _bypassIds, "SYG0001"]);
    }

    [Fact]
    public void EveryBypassAndToolFailureId_IsQualityBlock()
    {
        foreach (string id in _bypassIds.Append("SYG0001").Concat(ToolFailureRules.Ids))
        {
            Assert.True(RuleKinds.Embedded.TryGet(id, out RuleKindEntry? entry), id + " has no kind.");
            Assert.Equal(RuleKind.Quality, entry.Kind);
            Assert.Equal(RuleEffect.Block, entry.Effect);
        }
    }

    // DF-001 (operator, 2026-10-22): the layout rule is in BypassRules for its why/do/not text, but it is a consistency
    // rule with warn effect, not a blocking bypass.
    [Fact]
    public void LayoutRule_IsInBypassRulesAndIsConsistencyWarn()
    {
        Assert.True(BypassRules.TryGet("SY-LAYOUT", out _), "SY-LAYOUT is not in BypassRules.");
        Assert.True(RuleKinds.Embedded.TryGet("SY-LAYOUT", out RuleKindEntry? entry), "SY-LAYOUT has no kind.");

        Assert.Equal(RuleKind.Consistency, entry.Kind);
        Assert.Equal(RuleEffect.Warn, entry.Effect);
        Assert.Null(entry.Variant);
    }

    [Fact]
    public void TierRoleRule_IsInBypassRulesAndIsQualityBlock()
    {
        Assert.True(BypassRules.TryGet("SY-TIERROLE", out _), "SY-TIERROLE is not in BypassRules.");
        Assert.True(RuleKinds.Embedded.TryGet("SY-TIERROLE", out RuleKindEntry? entry), "SY-TIERROLE has no kind.");

        Assert.Equal(RuleKind.Quality, entry.Kind);
        Assert.Equal(RuleEffect.Block, entry.Effect);
        Assert.Null(entry.Variant);
    }

    [Fact]
    public void EveryBlockEntry_IsAQualityRule()
    {
        string[] consistencyBlocks =
        [
            .. RuleKinds.Embedded.Entries
                .Where(e => e.Effect is RuleEffect.Block && e.Kind is not RuleKind.Quality)
                .Select(e => e.Id),
        ];

        Assert.True(consistencyBlocks.Length is 0, "effect block on a rule that is not quality: " + string.Join(", ", consistencyBlocks));
    }

    [Theory]
    [InlineData("CA2100", RuleKind.Quality, RuleEffect.Block, null)]
    [InlineData("CA2000", RuleKind.Quality, RuleEffect.Warn, null)]
    [InlineData("CA5404", RuleKind.Quality, RuleEffect.Warn, null)]
    [InlineData("MA0039", RuleKind.Quality, RuleEffect.Block, null)]
    [InlineData("IDE0007", RuleKind.Consistency, RuleEffect.Warn, "var-vs-explicit")]
    [InlineData("IDE0008", RuleKind.Consistency, RuleEffect.Warn, "var-vs-explicit")]
    [InlineData("RCS1002", RuleKind.Consistency, RuleEffect.Warn, "braces")]
    [InlineData("RCS1004", RuleKind.Consistency, RuleEffect.Warn, "braces")]
    [InlineData("IDE0065", RuleKind.Consistency, RuleEffect.Warn, "using-placement")]
    [InlineData("IDE0040", RuleKind.Consistency, RuleEffect.Warn, "accessibility-modifiers")]
    [InlineData("RCS1018", RuleKind.Consistency, RuleEffect.Warn, "accessibility-modifiers")]
    [InlineData("RCS1013", RuleKind.Consistency, RuleEffect.Warn, "predefined-types")]
    public void StepFourSpotCheck_HasTheRuledKindEffectAndVariant(string id, RuleKind kind, RuleEffect effect, string? variant)
    {
        Assert.True(RuleKinds.Embedded.TryGet(id, out RuleKindEntry? entry), id + " has no kind.");

        Assert.Equal(kind, entry.Kind);
        Assert.Equal(effect, entry.Effect);
        Assert.Equal(variant, entry.Variant);
    }

    [Theory]
    [InlineData("SYA0201", RuleEffect.Block)]
    [InlineData("SYA0202", RuleEffect.Block)]
    [InlineData("SYA0203", RuleEffect.Block)]
    [InlineData("SYA0204", RuleEffect.Block)]
    [InlineData("SYA0205", RuleEffect.Warn)]
    public void ShapeRule_IsQualityWithTheRuledEffect(string id, RuleEffect effect)
    {
        Assert.True(RuleKinds.Embedded.TryGet(id, out RuleKindEntry? entry), id + " has no kind.");

        Assert.Equal(RuleKind.Quality, entry.Kind);
        Assert.Equal(effect, entry.Effect);
        Assert.Null(entry.Variant);
    }

    private static void AssertEveryIdHasAKind(IEnumerable<string> ids)
    {
        string[] missing = [.. ids.Where(id => !RuleKinds.Embedded.TryGet(id, out _)).Order(StringComparer.Ordinal)];

        Assert.True(missing.Length is 0, "no kind in src/Sy11a.Analyzers/policy/rule-kinds.json for: " + string.Join(", ", missing));
    }

    private static string[] CatalogIdsAtError()
    {
        string path = Path.Combine(RepositoryRoot.Find(), "catalog", "rules.json");
        using JsonDocument catalog = JsonDocument.Parse(File.ReadAllText(path));
        return
        [
            .. catalog.RootElement.GetProperty("rules").EnumerateArray()
                .Where(rule => IsAtError(rule))
                .Select(rule => rule.GetProperty("id").GetString()!),
        ];
    }

    private static bool IsAtError(JsonElement rule)
    {
        return rule.TryGetProperty("decision", out JsonElement decision)
            && decision.ValueKind is JsonValueKind.Object
            && decision.TryGetProperty("severity", out JsonElement severity)
            && string.Equals(severity.GetString(), "error", StringComparison.Ordinal);
    }
}
