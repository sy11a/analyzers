using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class VacuityReportTests
{
    private const string Base = "0123456789abcdef0123456789abcdef01234567";

    private static VacuityVerdict Verdict(string key, VacuityOutcome outcome, VacuityUnrunKind? kind = null, string? detail = null) =>
        new(new VacuityCandidate(key, "tests/X.cs", 3, IsTheory: false, 0, 0, OnlyInlineData: false, PinsReason: null), outcome, kind, detail, 1, 0, 1, []);

    [Fact]
    public void NoRows_SaysSo_AndNamesTheShortBase()
    {
        string text = VacuityReport.Render(Base, [], largeTierSkipped: false, skippedProjects: []);

        Assert.Contains("## Vacuity (base 0123456)", text, StringComparison.Ordinal);
        Assert.Contains("No new or changed test rows", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Large-tier", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SkippedProjects_AreNamed_AndTheNoRowsSentenceIsNotPrinted()
    {
        string text = VacuityReport.Render(Base, [], largeTierSkipped: false, skippedProjects: ["tests/A.Tests", "tests/B.Tests"]);

        Assert.DoesNotContain("No new or changed test rows", text, StringComparison.Ordinal);
        Assert.Contains("tests/A.Tests, tests/B.Tests", text, StringComparison.Ordinal);
        Assert.Contains("did not select", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SkippedProjects_AreNamedBesideTheCheckedRows()
    {
        string text = VacuityReport.Render(Base, [Verdict("Ns.C.Good", VacuityOutcome.Shows)], largeTierSkipped: false, skippedProjects: ["tests/A.Tests"]);

        Assert.Contains("1 row(s) checked", text, StringComparison.Ordinal);
        Assert.Contains("tests/A.Tests", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RowsThatShowTheChange_AreCountedNotListed()
    {
        string text = VacuityReport.Render(Base, [Verdict("Ns.C.Good", VacuityOutcome.Shows)], largeTierSkipped: true, skippedProjects: []);

        Assert.Contains("1 row(s) checked, 1 fail on the base as they should.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Ns.C.Good", text, StringComparison.Ordinal);
        Assert.Contains("Large-tier test projects are not checked", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryOtherVerdict_IsATableRowWithItsBaseOutcomeAndVerdict()
    {
        string text = VacuityReport.Render(
            Base,
            [
                Verdict("Ns.C.Vacuous", VacuityOutcome.Vacuous),
                Verdict("Ns.C.Pinned", VacuityOutcome.Pinned),
                Verdict("Ns.C.Marker", VacuityOutcome.PinnedMarkerNotNeeded),
                Verdict("Ns.C.Unrun", VacuityOutcome.Unrun, VacuityUnrunKind.BuildFailed, "the base build failed (CS0103)"),
            ],
            largeTierSkipped: false, skippedProjects: []);

        Assert.Contains("| Ns.C.Vacuous | passes | SYT-VACUOUS |", text, StringComparison.Ordinal);
        Assert.Contains("| Ns.C.Pinned | passes | SYT-PINNED |", text, StringComparison.Ordinal);
        Assert.Contains("| Ns.C.Marker | fails | SYT-PINNED (marker not needed) |", text, StringComparison.Ordinal);
        Assert.Contains("| Ns.C.Unrun | not run: the base build failed (CS0103) | SYT-VACUITY-UNRUN |", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACellWithAPipe_IsEscaped()
    {
        string text = VacuityReport.Render(Base, [Verdict("Ns.C.Row(a|b)", VacuityOutcome.Vacuous)], largeTierSkipped: false, skippedProjects: []);

        Assert.Contains("Ns.C.Row(a\\|b)", text, StringComparison.Ordinal);
    }
}
