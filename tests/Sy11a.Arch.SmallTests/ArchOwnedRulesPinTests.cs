using Sy11a.Analyzers.Architecture;
using Sy11a.Arch.Cli;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Pins <see cref="ProfileRuleOwnership.ArchOwnedIds"/> to the rule IDs sy11a-arch reports in profile mode: no ID that arch
/// reports may be missing (lint would double-report it), and no ID that arch does not report may be listed (lint would fail open).
/// </summary>
public sealed class ArchOwnedRulesPinTests
{
    // The use-judging profile pass (ArchProfileUseJudger) emits these two from the analyzer's descriptors; it holds them as
    // string literals, so the pin names them and checks them against the analyzer's own descriptor list below.
    private static readonly string[] _profileUseRuleIds = ["SYA0001", "SYA0002"];

    private static HashSet<string> ArchReportedInProfileMode()
        => new(RuleInfoTable.Rules.Select(r => r.Id).Concat(_profileUseRuleIds), StringComparer.Ordinal);

    [Fact]
    public void ArchOwnedIds_AreExactlyTheIdsArchReportsInProfileMode()
    {
        HashSet<string> reported = ArchReportedInProfileMode();
        HashSet<string> owned = new(ProfileRuleOwnership.ArchOwnedIds, StringComparer.Ordinal);

        Assert.All(reported, id => Assert.True(owned.Contains(id), id + " is reported by arch but not owned"));
        Assert.All(owned, id => Assert.True(reported.Contains(id), id + " is owned but arch does not report it"));
        Assert.Equal(reported.Count, ProfileRuleOwnership.ArchOwnedIds.Count);
    }

    [Fact]
    public void EveryRuleInfoTableId_IsArchOwned()
        => Assert.All(RuleInfoTable.Rules, rule => Assert.True(ProfileRuleOwnership.IsArchOwned(rule.Id), rule.Id));

    [Fact]
    public void TheProfileUseRules_AreDependencyAnalyzerRules_AndArchOwned()
    {
        HashSet<string> analyzerIds = new(new DependencyAnalyzer().SupportedDiagnostics.Select(d => d.Id), StringComparer.Ordinal);

        Assert.All(_profileUseRuleIds, id =>
        {
            Assert.True(analyzerIds.Contains(id), id);
            Assert.True(ProfileRuleOwnership.IsArchOwned(id), id);
        });
    }

    [Fact]
    public void BuildTimeOnlyIds_AreNotArchOwned()
    {
        string[] buildTimeOnly = ["SYA0003", "SYA0004", "SYA0105", "SYA0106", "SYA0201", "SYA0202", "SYA0203", "SYA0204", "SYA0205", "SYA0901"];
        HashSet<string> reported = ArchReportedInProfileMode();

        Assert.All(buildTimeOnly, id => Assert.False(ProfileRuleOwnership.IsArchOwned(id) || reported.Contains(id), id));
    }
}
