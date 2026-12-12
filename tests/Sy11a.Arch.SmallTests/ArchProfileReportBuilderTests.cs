using Sy11a.Arch.Cli;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Verdicts;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The effect split of the arch profile report (0006 step 4 S2): a warn-effect finding on the change goes to
/// <c>warnings</c>, a block-effect one stays failing, an id with no kind fails tagged "unknown".
/// </summary>
public sealed class ArchProfileReportBuilderTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private const string Hash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    // Ordinal order, as RuleKinds.Parse requires: SYA0001 blocks, SYA0101 warns, SYA0102 warns.
    private const string KindsJson = /*lang=json,strict*/ """
        [
          {"id":"SYA0001","kind":"quality","effect":"block","variant":null,"reason":"not allowed use"},
          {"id":"SYA0101","kind":"quality","effect":"warn","variant":null,"reason":"metric"},
          {"id":"SYA0102","kind":"quality","effect":"warn","variant":null,"reason":"metric, report-only"}
        ]
        """;

    private static readonly RuleKinds _kinds = RuleKinds.Parse(KindsJson);

    // SYA0101 and SYA0107 are the gating symbol-wide metrics; the shipped policy gives both warn effect.
    [Theory]
    [InlineData("SYA0101")]
    [InlineData("SYA0107")]
    public void ASymbolWideGatingMetric_IsAWarning_AndTheRunIsClean(string rule)
    {
        ArchProfileWalkResult walked = new([], [Finding(rule, "App/A.cs", 40)], [], []);

        ProfileFinding warning = AssertCleanWithOneWarning(Build(walked, kinds: null));

        Assert.Equal((rule, 40, "quality", "warn"), (warning.RuleId, warning.StartLine, warning.Kind, warning.Effect));
    }

    [Fact]
    public void ABlockIdOnAChangedLine_StaysFailing_NextToASymbolWideWarning()
    {
        ArchProfileWalkResult walked = new([Finding("SYA0001", "App/A.cs", 3)], [Finding("SYA0101", "App/A.cs", 40)], [], []);

        ProfileReport report = Build(walked, _kinds);

        Assert.Equal("findings", report.Status);
        Assert.Equal(1, report.ExitCode);
        ProfileFinding failing = Assert.Single(report.Failing);
        Assert.Equal<(string, string?, string?)>(("SYA0001", null, null), (failing.RuleId, failing.Kind, failing.Effect));
        Assert.Equal("SYA0101", Assert.Single(report.Warnings!).RuleId);
        Assert.Equal("sy11a-arch", report.Tool);
    }

    [Fact]
    public void AWarnIdOnAChangedLine_IsAWarning_AndOnAnUnchangedLineIsNearbyAndUntagged()
    {
        ArchProfileWalkResult walked = new([Finding("SYA0101", "App/A.cs", 3), Finding("SYA0101", "App/A.cs", 30)], [], [Finding("SYA0102", "App/A.cs", 50)], []);

        ProfileReport report = Build(walked, _kinds);

        Assert.Equal(0, report.ExitCode);
        Assert.Equal(3, Assert.Single(report.Warnings!).StartLine);
        Assert.Equal<(string, int, string?)>([("SYA0101", 30, null), ("SYA0102", 50, null)], report.Nearby.Select(f => (f.RuleId, f.StartLine, f.Kind)));
    }

    [Fact]
    public void AnIdWithNoKindOnAChangedLine_FailsTaggedUnknown()
    {
        ArchProfileWalkResult walked = OnChangedLines(Finding("SYA9999", "App/A.cs", 3));

        ProfileReport report = Build(walked, _kinds);

        Assert.Equal(1, report.ExitCode);
        Assert.Null(report.Warnings);
        ProfileFinding failing = Assert.Single(report.Failing);
        Assert.Equal(("SYA9999", "unknown", "block"), (failing.RuleId, failing.Kind, failing.Effect));
    }

    [Fact]
    public void Warnings_AreSortedLikeFailing()
    {
        ArchProfileWalkResult walked = new(
            [Finding("SYA0101", "App/B.cs", 3)],
            [Finding("SYA0101", "App/A.cs", 40), Finding("SYA0101", "App/A.cs", 3)],
            [],
            []);
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/B.cs"] = new(WholeFile: true, []), ["App/A.cs"] = new(WholeFile: true, []) });

        ProfileReport report = ArchProfileReportBuilder.Build(walked, change, "0.0.0", "2026-01-01T00:00:00Z", "sy11a-arch", verdictPass: null, _kinds);

        Assert.Equal<(string, int)>([("App/A.cs", 3), ("App/A.cs", 40), ("App/B.cs", 3)], report.Warnings!.Select(f => (f.Path, f.StartLine)));
    }

    [Fact]
    public void WithoutAWarnFinding_WarningsIsNullAndTheFailingFindingIsUntagged()
    {
        ArchProfileWalkResult walked = new([Finding("SYA0001", "App/A.cs", 3)], [], [], []);

        ProfileReport report = Build(walked, kinds: null);

        Assert.Null(report.Warnings);
        Assert.Null(Assert.Single(report.Failing).Kind);
    }

    // The kinds passed in are the ones that decide: with SYA0101 listed as block the metric fails again.
    [Fact]
    public void TheKindsPassedIn_DecideTheEffect()
    {
        RuleKinds blocking = RuleKinds.Parse(/*lang=json,strict*/ """[{"id":"SYA0101","kind":"quality","effect":"block","variant":null,"reason":"r"}]""");
        ArchProfileWalkResult walked = new([], [Finding("SYA0101", "App/A.cs", 40)], [], []);

        ProfileReport report = Build(walked, blocking);

        Assert.Equal(1, report.ExitCode);
        Assert.Null(report.Warnings);
        Assert.Null(Assert.Single(report.Failing).Kind);
    }

    // #512 item 4: a verdict for a rule that warns in profile mode is listed as expired, whether or not the symbol is
    // still there; a verdict for a block rule keeps its own state.
    [Fact]
    public void AVerdictForAWarnRule_IsListedAsExpiredWithTheReason_AndABlockRulesVerdictKeepsItsState()
    {
        ArchProfileWalkResult walked = new([], [Finding("SYA0101", "App/A.cs", 40)], [], []);
        ArchProfileVerdictPass pass = new(
            VerdictCompilations.FromCompilations([], "/virtual-root"),
            [
                new VerdictCheckResult(new VerdictEntry("SYA0001", "M:A.Gone", Hash, "block reason", new DateOnly(2026, 3, 4)), VerdictState.Gone),
                new VerdictCheckResult(new VerdictEntry("SYA0101", "M:A.Fine", Hash, "warn reason", new DateOnly(2026, 1, 2)), VerdictState.Valid),
            ]);
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/A.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]) });

        ProfileReport report = ArchProfileReportBuilder.Build(walked, change, "0.0.0", "2026-01-01T00:00:00Z", "sy11a-arch", pass, _kinds);

        Assert.Equal(
            [
                new ProfileExpiredVerdict("SYA0001", "M:A.Gone", "gone", "block reason", "2026-03-04"),
                new ProfileExpiredVerdict("SYA0101", "M:A.Fine", "rule warns in profile mode", "warn reason", "2026-01-02"),
            ],
            report.ExpiredVerdicts);
        Assert.Equal("clean", report.Status);
    }

    // #512 item 5: the verdict pass is decided from what is left failing after the effect split. A change whose
    // findings are all warnings (or nearby) builds none; a block-effect `.cs` finding on the change starts one.
    [Fact]
    public void BlockingFindings_AreTheBlockEffectOnesOnTheChange_AfterTheEffectSplit()
    {
        ArchProfileWalkResult walked = new(
            [Finding("SYA0001", "App/A.cs", 3), Finding("SYA0101", "App/A.cs", 3), Finding("SYA0001", "App/A.cs", 30)],
            [Finding("SYA0101", "App/A.cs", 40)],
            [Finding("SYA0001", "App/A.cs", 50)],
            []);
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/A.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]) });

        IReadOnlyList<ProfileFinding> blocking = ArchProfileReportBuilder.BlockingFindings(walked, change, _kinds);

        Assert.Equal<(string, int)>([("SYA0001", 3)], blocking.Select(static f => (f.RuleId, f.StartLine)));
    }

    [Fact]
    public void RunIfNeeded_WithOnlyWarningsLeft_BuildsNoPass_AndABlockingCsFindingOrAnArchOwnedVerdictStartsOne()
    {
        VerdictEntry archOwned = new("SYA0101", "M:A.B", Hash, "r", new DateOnly(2026, 1, 2));
        ProfileFinding block = Finding("SYA0001", "App/A.cs", 3);
        ProfileFinding outsideCs = Finding("SYA0001", "App/App.csproj", 3);

        Assert.Null(ArchProfileVerdictPass.RunIfNeeded([], [], "/virtual-root", []));
        Assert.Null(ArchProfileVerdictPass.RunIfNeeded([], [], "/virtual-root", [outsideCs]));
        Assert.NotNull(ArchProfileVerdictPass.RunIfNeeded([], [], "/virtual-root", [block]));
        Assert.NotNull(ArchProfileVerdictPass.RunIfNeeded([archOwned], [], "/virtual-root", []));
    }

    private static ProfileReport Build(ArchProfileWalkResult walked, RuleKinds? kinds)
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/A.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]) });
        return ArchProfileReportBuilder.Build(walked, change, "0.0.0", "2026-01-01T00:00:00Z", "sy11a-arch", verdictPass: null, kinds);
    }

    // The run is clean and its one warning is returned for the caller's own checks.
    private static ProfileFinding AssertCleanWithOneWarning(ProfileReport report)
    {
        Assert.Equal("clean", report.Status);
        Assert.Equal(0, report.ExitCode);
        Assert.Empty(report.Failing);
        return Assert.Single(report.Warnings!);
    }

    private static ArchProfileWalkResult OnChangedLines(params ProfileFinding[] findings) => new(findings, [], [], []);

    private static ProfileFinding Finding(string rule, string path, int line) => new(rule, "error", "msg", path, line, 5, line, 10);

    private static WorkingTreeChange Change(Dictionary<string, ChangedFileLines> files)
        => new("main", Sha, new ChangedLines(new Dictionary<string, ChangedFileLines>(files, StringComparer.Ordinal), NoRepositoryRoot.Value));
}
