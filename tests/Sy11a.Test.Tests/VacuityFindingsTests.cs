using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class VacuityFindingsTests
{
    private const string Base = "0123456789abcdef";
    private const string Reason = "guards the narrowing fix";

    private static VacuityCandidate Candidate(bool isTheory = false, string? pins = null) =>
        new("Ns.C.Row", "tests/X.cs", 42, isTheory, 2, isTheory ? null : 0, OnlyInlineData: true, pins);

    private static VacuityVerdict Verdict(VacuityOutcome outcome, VacuityCandidate candidate, VacuityUnrunKind? kind = null, string? detail = null,
        int required = 1, int failed = 0, int total = 1, params string[] passing) =>
        new(candidate, outcome, kind, detail, required, failed, total, passing);

    private static Finding Single(VacuityVerdict verdict)
    {
        List<Finding> findings = VacuityFindings.For([verdict], Base);
        return Assert.Single(findings);
    }

    [Fact]
    public void Vacuous_IsAnErrorNamingTheRowTheBaseAndTheFix()
    {
        Finding finding = Single(Verdict(VacuityOutcome.Vacuous, Candidate()));

        Assert.Equal("SYT-VACUOUS", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.StartsWith("Ns.C.Row passes on the base commit 0123456 as well", finding.Message, StringComparison.Ordinal);
        Assert.Contains("[Trait(\"Pins\"", finding.Message, StringComparison.Ordinal);
        Assert.Contains(". Fix: make the row fail on the base commit", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith(".", finding.Message, StringComparison.Ordinal);
        Assert.Equal("tests/X.cs", finding.Path);
        Assert.Equal(42, finding.StartLine);
    }

    [Fact]
    public void VacuousTheory_NamesTheCountAndThePassingRows()
    {
        Finding finding = Single(Verdict(VacuityOutcome.Vacuous, Candidate(isTheory: true), required: 2, failed: 1, total: 3, passing: ["Row(b)", "Row(c)"]));

        Assert.Equal("SYT-VACUOUS", finding.RuleId);
        Assert.Contains("2 data rows must fail", finding.Message, StringComparison.Ordinal);
        Assert.Contains("only 1 do (Row(b), Row(c))", finding.Message, StringComparison.Ordinal);
        Assert.Contains(". Fix: ", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pinned_IsANoteWithTheReason()
    {
        Finding finding = Single(Verdict(VacuityOutcome.Pinned, Candidate(pins: Reason)));

        Assert.Equal("SYT-PINNED", finding.RuleId);
        Assert.Equal("note", finding.Level);
        Assert.Contains(Reason, finding.Message, StringComparison.Ordinal);
        Assert.Contains(". Fix: confirm in the review", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PinnedMarkerNotNeeded_IsANoteThatSaysToRemoveTheTrait()
    {
        Finding finding = Single(Verdict(VacuityOutcome.PinnedMarkerNotNeeded, Candidate(pins: Reason)));

        Assert.Equal("SYT-PINNED", finding.RuleId);
        Assert.Equal("note", finding.Level);
        Assert.Contains("the marker is not needed", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith(". Fix: remove the Pins trait.", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unrun_IsANoteWithTheReason()
    {
        Finding finding = Single(Verdict(VacuityOutcome.Unrun, Candidate(), VacuityUnrunKind.BuildFailed, "base build failed: CS0246"));

        Assert.Equal("SYT-VACUITY-UNRUN", finding.RuleId);
        Assert.Equal("note", finding.Level);
        Assert.Contains("base build failed: CS0246", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith(". Fix: check this row by hand or by the mutation run; vacuity was not measured.", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Shows_YieldsNoFinding() =>
        Assert.Empty(VacuityFindings.For([Verdict(VacuityOutcome.Shows, Candidate())], Base));

    [Fact]
    public void OnlyTheVacuousIdIsAnError()
    {
        List<Finding> findings = VacuityFindings.For(
        [
            Verdict(VacuityOutcome.Vacuous, Candidate()),
            Verdict(VacuityOutcome.Pinned, Candidate(pins: Reason)),
            Verdict(VacuityOutcome.PinnedMarkerNotNeeded, Candidate(pins: Reason)),
            Verdict(VacuityOutcome.Unrun, Candidate(), VacuityUnrunKind.TimeGuard, "time guard"),
            Verdict(VacuityOutcome.Shows, Candidate()),
        ], Base);

        Assert.Equal(4, findings.Count);
        Assert.Equal<IEnumerable<string>>(["SYT-VACUOUS"], findings.Where(f => f.Level is "error").Select(f => f.RuleId));
        Assert.All(findings, f => Assert.Contains(". Fix: ", f.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void ShortBaseSha_IsUsedAsIs() =>
        Assert.Contains("commit abc ", VacuityFindings.For([Verdict(VacuityOutcome.Vacuous, Candidate())], "abc")[0].Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("SYT-VACUOUS")]
    [InlineData("SYT-PINNED")]
    [InlineData("SYT-VACUITY-UNRUN")]
    public void EachIdHasARuleWithWhyDoNot(string id)
    {
        Assert.True(TestRules.TryGet(id, out RuleInfo? rule));
        Assert.Equal(id, rule.Id);
        Assert.False(string.IsNullOrWhiteSpace(rule.Why));
        Assert.False(string.IsNullOrWhiteSpace(rule.Do));
        Assert.False(string.IsNullOrWhiteSpace(rule.Not));
    }

    [Fact]
    public void TheFindingIdConstantsMatchTheRuleTable()
    {
        Assert.True(TestRules.TryGet(VacuityFindings.VacuousId, out _));
        Assert.True(TestRules.TryGet(VacuityFindings.PinnedId, out _));
        Assert.True(TestRules.TryGet(VacuityFindings.UnrunId, out _));
    }
}
