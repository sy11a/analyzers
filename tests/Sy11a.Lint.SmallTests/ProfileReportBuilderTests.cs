using Sy11a.Gate.Workspace;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Variants;
using Sy11a.Lint.Cli.Profile;
using static Sy11a.Lint.SmallTests.ProfileReportInputs;

namespace Sy11a.Lint.SmallTests;

public sealed class ProfileReportBuilderTests
{
    private static readonly RuleKinds _kinds = EffectKinds.Kinds;

    // The two changes most tests run against: line 3 of App/x.cs edited, and App/x.cs new as a whole.
    private static readonly WorkingTreeChange _lineThreeOfX = Lines("App/x.cs", 3, 3);
    private static readonly WorkingTreeChange _allOfX = WholeFile("App/x.cs");

    // The finding's path is the '/' form ReportBuilder produces (PathHelper.MakeRepoRelative); on Linux and macOS the
    // working-tree change keys the file by git's raw path, backslash included. ChangedLines normalises its keys, so the two meet.
    [Fact]
    public void FindingInAnUntrackedFileWithABackslashInItsName_FailsOnEveryOs()
    {
        Finding finding = Finding("CA2100", "App/a/b.cs", 5);

        ProfileReport profile = Build([finding], WholeFile("App/a\\b.cs"));

        AssertFindings(profile);
        Assert.Equal("App/a/b.cs", Assert.Single(profile.Failing).Path);
        Assert.Empty(profile.Nearby);
    }

    [Fact]
    public void FindingsInAnEditedFileWithABackslashInItsName_SplitByChangedLineOnEveryOs()
    {
        ProfileReport profile = Build([Finding("CA2100", "App/a/b.cs", 5), Finding("CA2100", "App/a/b.cs", 50)], Lines("App/a\\b.cs", 5, 5));

        AssertFindings(profile);
        Assert.Equal(5, Assert.Single(profile.Failing).StartLine);
        Assert.Equal(50, Assert.Single(profile.Nearby).StartLine);
    }

    [Fact]
    public void FindingWithABackslashPath_IsReportedWithTheSlashForm()
    {
        ProfileReport profile = Build([Finding("CA2100", "App\\a\\b.cs", 5)], WholeFile("App/a/b.cs"));

        Assert.Equal("App/a/b.cs", Assert.Single(profile.Failing).Path);
    }

    [Fact]
    public void PreExistingBypassesInUnchangedConfigFiles_AreListedWithTheChangedFilesTheyCover_AndDoNotFail()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
            ["Lib/y.cs"] = new(WholeFile: false, [new ChangedLineRange(4, 4)]),
        });
        Finding noWarn = Finding("SY-NOWARN", "App/App.csproj", 7);
        Finding severity = Finding("SY-SEVERITY", "App/.editorconfig", 2);
        Finding rootSeverity = Finding("SY-SEVERITY", ".editorconfig", 9);

        ProfileReport profile = Build([noWarn, severity, rootSeverity], change);

        AssertClean(profile);
        Assert.Empty(profile.Nearby);
        Assert.Equal(0, profile.UnchangedFileFindings);
        Assert.Equal(3, profile.Bypasses.Count);
        ProfileBypass first = profile.Bypasses[0];
        Assert.Equal(("SY-NOWARN", "App/App.csproj", 7), (first.RuleId, first.Path, first.Line));
        Assert.Equal(noWarn.Message, first.Message);
        Assert.Equal(["App/x.cs", "Lib/y.cs"], first.CoversChangedFiles);
        Assert.Equal(["App/x.cs"], profile.Bypasses[1].CoversChangedFiles);
        Assert.Equal(["App/x.cs", "Lib/y.cs"], profile.Bypasses[2].CoversChangedFiles);
    }

    [Theory]
    [InlineData("/home/u/App/.editorconfig")]
    [InlineData("../x.props")]
    [InlineData("build/x.props")]
    [InlineData("App/App.csproj")]
    [InlineData(".globalconfig")]
    [InlineData("App/../x/.editorconfig")]
    [InlineData("./App/.editorconfig")]
    public void ABypassThatIsNotARelativeEditorconfigOrDirectoryBuildFile_CoversEveryChangedFile(string bypassPath)
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
            ["Lib/y.cs"] = new(WholeFile: false, [new ChangedLineRange(4, 4)]),
            ["z.cs"] = new(WholeFile: false, [new ChangedLineRange(5, 5)]),
        });

        ProfileReport profile = Build([Finding("SY-NOWARN", bypassPath, 7)], change);

        Assert.Equal(["App/x.cs", "Lib/y.cs", "z.cs"], Assert.Single(profile.Bypasses).CoversChangedFiles);
    }

    [Fact]
    public void ANestedEditorconfigBypass_CoversOnlyItsOwnDirectory()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            ["App/Sub/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
            ["App/y.cs"] = new(WholeFile: false, [new ChangedLineRange(4, 4)]),
        });

        ProfileReport profile = Build([Finding("SY-SEVERITY", "App/Sub/.editorconfig", 2)], change);

        Assert.Equal(["App/Sub/x.cs"], Assert.Single(profile.Bypasses).CoversChangedFiles);
    }

    [Fact]
    public void ADirectoryBuildPropsBypass_CoversOnlyItsOwnDirectory()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            ["App/Sub/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
            ["App/y.cs"] = new(WholeFile: false, [new ChangedLineRange(4, 4)]),
            ["Lib/z.cs"] = new(WholeFile: false, [new ChangedLineRange(5, 5)]),
        });

        ProfileReport profile = Build([Finding("SY-NOWARN", "App/Directory.Build.props", 2)], change);

        Assert.Equal(["App/Sub/x.cs", "App/y.cs"], Assert.Single(profile.Bypasses).CoversChangedFiles);
    }

    [Fact]
    public void ABypassThatCoversNoChangedFile_IsStillListed()
    {
        WorkingTreeChange onlyLib = Lines("Lib/y.cs", 4, 4);

        ProfileReport profile = Build([Finding("SY-SEVERITY", "App/.editorconfig", 7)], onlyLib);

        AssertClean(profile);
        Assert.Empty(Assert.Single(profile.Bypasses).CoversChangedFiles);
    }

    [Theory]
    [InlineData("SY-NOWARN", "App/App.csproj")]
    [InlineData("SY-SEVERITY", "App/.editorconfig")]
    [InlineData("SY-TIERROLE", "App/App.csproj")]
    public void ABypassOnAChangedLine_Fails_AndIsNotInBypasses(string rule, string path)
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            [path] = new(WholeFile: false, [new ChangedLineRange(7, 7)]),
            ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
        });

        ProfileReport profile = Build([Finding(rule, path, 7)], change);

        AssertFindings(profile);
        Assert.Equal(rule, Assert.Single(profile.Failing).RuleId);
        Assert.Empty(profile.Bypasses);
    }

    [Fact]
    public void ABypassOnAnUnchangedLineOfAChangedConfigFile_IsABypassNotNearby()
    {
        ProfileReport profile = Build([Finding("SY-NOWARN", "App/App.csproj", 7)], Lines("App/App.csproj", 2, 2));

        AssertClean(profile);
        Assert.Empty(profile.Nearby);
        Assert.Equal(["App/App.csproj"], Assert.Single(profile.Bypasses).CoversChangedFiles);
    }

    [Fact]
    public void ABypassInANewConfigFile_Fails()
    {
        ProfileReport profile = Build([Finding("SY-SEVERITY", "App/.editorconfig", 2)], WholeFile("App/.editorconfig"));

        AssertFindings(profile);
        Assert.Empty(profile.Bypasses);
        _ = Assert.Single(profile.Failing);
    }

    [Fact]
    public void ABypassDoesNotChangeTheStatusOfAReportWithOtherFailingFindings()
    {
        ProfileReport profile = Build([Finding("CA2100", "App/x.cs", 3), Finding("SY-NOWARN", "App/App.csproj", 7)], _allOfX);

        AssertFindings(profile);
        Assert.Equal(("CA2100", "SY-NOWARN"), (Assert.Single(profile.Failing).RuleId, Assert.Single(profile.Bypasses).RuleId));
    }

    [Fact]
    public void ACompilerErrorOnAChangedLine_IsFailingAndNotBuilt_ExitTwoWins()
    {
        ProfileReport profile = BuildOnTheChangedLine("CS1002");

        ProfileProblem problem = AssertNotBuilt(profile);
        Assert.Equal("CS1002", Assert.Single(profile.Failing).RuleId);
        Assert.Equal("App.csproj has build errors (CS1002 App/x.cs); analysis incomplete", problem.Message);
    }

    [Fact]
    public void ACompilerErrorInAnUnchangedFile_IsNotBuiltAndExitTwo()
    {
        ProfileReport profile = Build([Finding("CS1002", "Lib/Broken.cs", 1, ["Lib"])], _lineThreeOfX);

        ProfileProblem problem = AssertNotBuilt(profile);
        Assert.Empty(profile.Failing);
        Assert.Contains("Lib.csproj has build errors (CS1002 Lib/Broken.cs)", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAnalyzerFindingAtLevelErrorInAnUnchangedFile_IsNotABuildFailure()
    {
        ProfileReport profile = Build([Finding("CA2100", "Lib/Old.cs", 9, ["Lib"])], _lineThreeOfX);

        AssertClean(profile);
        Assert.Empty(profile.Problems);
        Assert.Equal(1, profile.UnchangedFileFindings);
    }

    [Theory]
    [InlineData("CS8785")]
    [InlineData("CS8032")]
    public void AToolFailureIdAtLevelErrorInAnUnchangedFile_IsNotABuildFailure(string id)
    {
        ProfileReport profile = Build([Finding(id, "Lib/Old.cs", 9, ["Lib"])], _lineThreeOfX);

        Assert.DoesNotContain(profile.Problems, p => p.Id is "SY-NOTBUILT");
        AssertClean(profile);
    }

    [Fact]
    public void ACompilerSyntaxErrorInAnUnchangedFile_StillGivesNotBuilt_ControlForTheToolFailureIds()
    {
        ProfileReport profile = Build([Finding("CS1002", "Lib/Old.cs", 9, ["Lib"])], _lineThreeOfX);

        Assert.Equal("SY-NOTBUILT", Assert.Single(profile.Problems).Id);
    }

    [Fact]
    public void AToolBuildProblemFromTheBuildLogger_GivesStatusErrorAndExitTwo()
    {
        WorkingTreeChange change = _lineThreeOfX;
        ToolProblem buildProblem = new("SY-BUILD", "NETSDK1064: package not found");

        ProfileReport profile = ProfileReportBuilder.Build(
            new CheckReport(CheckStatus.Findings, 2, [], [], [buildProblem], []), change, "/repo", "0.0.0", "2026-01-01T00:00:00Z");

        AssertError(profile);
        Assert.Equal("SY-BUILD", Assert.Single(profile.Problems).Id);
    }

    // 0006 R-060, second guard: the arch owns these ids in profile mode, so a build finding that carries one never reaches the
    // classification (a repository .editorconfig can beat the inject's globalconfig).
    public static TheoryData<string> ArchOwned() => [.. ProfileRuleOwnership.ArchOwnedIds];

    [Theory]
    [MemberData(nameof(ArchOwned))]
    public void AnArchOwnedFindingOnAChangedLine_IsDroppedEntirely(string rule)
    {
        ProfileReport profile = BuildOnTheChangedLine(rule);

        AssertClean(profile);
        Assert.Empty(profile.Nearby);
        Assert.Empty(profile.Bypasses);
        Assert.Empty(profile.Problems);
        Assert.Equal(0, profile.UnchangedFileFindings);
    }

    [Fact]
    public void AnArchOwnedFindingInAnUnchangedLineOrFile_IsNotNearbyAndNotCounted()
    {
        Finding[] outsideTheChange = [Finding("SYA0101", "App/x.cs", 40), Finding("SYA0102", "Lib/old.cs", 9, ["Lib"])];

        ProfileReport profile = Build(outsideTheChange, _lineThreeOfX);

        Assert.Empty(profile.Nearby);
        Assert.Empty(profile.Failing);
        Assert.Equal(0, profile.UnchangedFileFindings);
    }

    [Fact]
    public void AnArchOwnedFindingInANewFile_IsDropped()
    {
        ProfileReport profile = Build([Finding("SYA0101", "App/New.cs", 7)], WholeFile("App/New.cs"));

        AssertClean(profile);
    }

    // The build-time architecture ids are not arch-owned, so they reach the classification; the shipped policy decides
    // their effect: SYA0003 and SYA0901 block, SYA0004, SYA0105 and SYA0106 warn.
    [Theory]
    [InlineData("SYA0003")]
    [InlineData("SYA0901")]
    public void ABuildTimeArchitectureIdWithBlockEffectOnAChangedLine_StillFails(string rule)
    {
        ProfileReport profile = BuildOnTheChangedLine(rule);

        AssertFindings(profile);
        Assert.Equal(rule, Assert.Single(profile.Failing).RuleId);
    }

    [Theory]
    [InlineData("SYA0004")]
    [InlineData("SYA0105")]
    [InlineData("SYA0106")]
    public void ABuildTimeArchitectureIdWithWarnEffectOnAChangedLine_IsAWarning(string rule)
    {
        ProfileReport profile = BuildOnTheChangedLine(rule);

        AssertClean(profile);
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal((rule, "warn"), (warning.RuleId, warning.Effect));
    }

    // 0006 step 4 S2: the effect split. A warn-effect finding on the change goes to `warnings` with its kind and effect;
    // a block-effect one stays failing, untagged; exit 1 if and only if `failing` is not empty.
    [Fact]
    public void ABlockAndAWarnFindingOnChangedLines_ExitOne_EachInItsList()
    {
        ProfileReport profile = Build([Finding("CA2100", "App/x.cs", 3), Finding("IDE0008", "App/x.cs", 4)], Lines("App/x.cs", 3, 4), _kinds);

        AssertFindings(profile);
        ProfileFinding failing = Assert.Single(profile.Failing);
        Assert.Equal<(string, int, string?, string?)>(("CA2100", 3, null, null), (failing.RuleId, failing.StartLine, failing.Kind, failing.Effect));
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal(("IDE0008", 4, "consistency", "warn"), (warning.RuleId, warning.StartLine, warning.Kind, warning.Effect));
        Assert.Empty(profile.Nearby);
    }

    [Theory]
    [InlineData("IDE0008", "consistency")]
    [InlineData("CA1010", "quality")]
    public void AWarnFindingAlone_ExitZero_AndTheStatusIsClean(string rule, string kind)
    {
        ProfileReport profile = Build([Finding(rule, "App/x.cs", 3)], _allOfX, _kinds);

        AssertClean(profile);
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal((rule, "error", kind, "warn"), (warning.RuleId, warning.Level, warning.Kind, warning.Effect));
    }

    [Fact]
    public void AWarnFindingOnAnUnchangedLine_IsNearbyAndUntagged()
    {
        ProfileReport profile = Build([Finding("IDE0008", "App/x.cs", 30)], _lineThreeOfX, _kinds);

        AssertClean(profile);
        Assert.Null(profile.Warnings);
        ProfileFinding nearby = Assert.Single(profile.Nearby);
        Assert.Equal<(string, string?, string?)>(("IDE0008", null, null), (nearby.RuleId, nearby.Kind, nearby.Effect));
    }

    [Fact]
    public void WithoutAWarnFinding_WarningsIsNull()
    {
        ProfileReport profile = Build([Finding("CA2100", "App/x.cs", 3)], _allOfX, _kinds);

        Assert.Null(profile.Warnings);
        Assert.Null(Assert.Single(profile.Failing).Kind);
    }

    [Fact]
    public void WarningsKeepTheOrderOfTheFindings()
    {
        ProfileReport profile = Build([Finding("IDE0008", "App/x.cs", 2), Finding("CA2100", "App/x.cs", 3), Finding("CA1010", "App/x.cs", 4)], _allOfX, _kinds);

        Assert.Equal<(string, int)>([("IDE0008", 2), ("CA1010", 4)], profile.Warnings!.Select(f => (f.RuleId, f.StartLine)));
    }

    [Fact]
    public void AnIdWithNoKindOnAChangedLine_FailsTaggedUnknown()
    {
        ProfileReport profile = Build([Finding("XX9999", "App/x.cs", 3), Finding("CA2100", "App/x.cs", 3)], _lineThreeOfX, _kinds);

        AssertFindings(profile);
        Assert.Null(profile.Warnings);
        Assert.Equal<(string, string?, string?)>(
            [("XX9999", "unknown", "block"), ("CA2100", null, null)],
            profile.Failing.Select(f => (f.RuleId, f.Kind, f.Effect)));
    }

    [Fact]
    public void AnIdWithNoKindOnAnUnchangedLine_IsNearbyAndUntagged()
    {
        ProfileReport profile = Build([Finding("XX9999", "App/x.cs", 30)], _lineThreeOfX, _kinds);

        AssertClean(profile);
        Assert.Null(Assert.Single(profile.Nearby).Kind);
    }

    // Without `kinds` the builder reads the policy shipped in the gate: CA1822 warns there, SY-NOWARN blocks.
    [Fact]
    public void WithoutKinds_TheEmbeddedPolicyDecidesTheEffect()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/x.cs"] = new(WholeFile: true, []), ["App/App.csproj"] = new(WholeFile: true, []) });

        ProfileReport profile = Build([Finding("CA1822", "App/x.cs", 3), Finding("SY-NOWARN", "App/App.csproj", 7)], change);

        Assert.Equal("SY-NOWARN", Assert.Single(profile.Failing).RuleId);
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal(("CA1822", "quality", "warn"), (warning.RuleId, warning.Kind, warning.Effect));
    }

    [Fact]
    public void AnArchOwnedFindingNextToALintFinding_LeavesOnlyTheLintFinding()
    {
        ProfileReport profile = Build([Finding("SYA0101", "App/x.cs", 3), Finding("CA2100", "App/x.cs", 3), Finding("SYA0003", "App/x.cs", 3)], _lineThreeOfX);

        Assert.Equal<string>(["CA2100", "SYA0003"], profile.Failing.Select(f => f.RuleId).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Empty(profile.Nearby);
    }

    // Decision 0009: the SY-SANDBOX note (empty path) is the report's own line, not a code finding. It must not turn a clean
    // profile run into findings, a bypass, or a nearby/unchanged entry, however many changed files there are.
    [Fact]
    public void TheSandboxNoteWithAnEmptyPath_IsInNoListAndDoesNotCount()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
            ["App/New.cs"] = new(WholeFile: true, []),
        });
        Finding note = new("SY-SANDBOX", "note", "the build ran unsandboxed", string.Empty, 0, 0, 0, 0, [], []);

        ProfileReport profile = Build([note], change);

        AssertClean(profile);
        Assert.Empty(profile.Nearby);
        Assert.Empty(profile.Bypasses);
        Assert.Equal(0, profile.UnchangedFileFindings);
    }

    [Fact]
    public void TheSandboxNoteNextToARealFinding_LeavesOnlyTheRealFinding()
    {
        Finding note = new("SY-SANDBOX", "note", "the build ran unsandboxed", string.Empty, 0, 0, 0, 0, [], []);

        ProfileReport profile = Build([note, Finding("CA2100", "App/x.cs", 3)], _lineThreeOfX);

        AssertFindings(profile);
        Assert.Equal("CA2100", Assert.Single(profile.Failing).RuleId);
        Assert.Empty(profile.Nearby);
        Assert.Empty(profile.Bypasses);
        Assert.Equal(0, profile.UnchangedFileFindings);
    }

    // Only the empty-path note is exempt: an SY-SANDBOX finding that carries a path came from somewhere else and is classified
    // like any finding.
    [Fact]
    public void ASandboxFindingWithAPathOnAChangedLine_FailsLikeAnyFinding()
    {
        ProfileReport profile = BuildOnTheChangedLine("SY-SANDBOX");

        AssertFindings(profile);
        Assert.Equal("SY-SANDBOX", Assert.Single(profile.Failing).RuleId);
    }

    [Fact]
    public void ASandboxFindingWithAPathOutsideTheChangedLines_IsNearby()
    {
        ProfileReport profile = Build([Finding("SY-SANDBOX", "App/x.cs", 40)], _lineThreeOfX);

        AssertClean(profile);
        Assert.Equal("SY-SANDBOX", Assert.Single(profile.Nearby).RuleId);
    }

    // 0006 step 4 S4 (R-044): the per-file habit. A finding the habit covers leaves the report, whatever its effect; the
    // habit's own warnings join the policy warnings in one list sorted by path, line and column.
    [Fact]
    public void HabitWarnings_MergeWithPolicyWarnings_SortedByPathLineAndColumn()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            ["App/x.cs"] = new(WholeFile: true, []),
            ["App/a.cs"] = new(WholeFile: false, [new ChangedLineRange(9, 9)]),
        });
        ProfileHabits habits = Habits(
            [HabitWarning("App/x.cs", 4, 1), HabitWarning("App/a.cs", 9, 9), HabitWarning("App/x.cs", 2, 9)]);

        ProfileReport profile = BuildWithHabits([Finding("CA1010", "App/x.cs", 3), Finding("CA1010", "App/x.cs", 4)], change, habits);

        Assert.Equal(0, profile.ExitCode);
        Assert.Equal<(string, string, int, int)>(
            [("IDE0007", "App/a.cs", 9, 9), ("IDE0007", "App/x.cs", 2, 9), ("CA1010", "App/x.cs", 3, 5), ("IDE0007", "App/x.cs", 4, 1), ("CA1010", "App/x.cs", 4, 5)],
            profile.Warnings!.Select(static f => (f.RuleId, f.Path, f.StartLine, f.StartColumn)));
    }

    [Fact]
    public void HabitWarningsAlone_AreTheWarnings_AndTheRunIsClean()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(2, 2)]) });

        ProfileReport profile = BuildWithHabits([], change, Habits([HabitWarning("App/x.cs", 2, 9)]));

        Assert.Equal(("clean", 0), (profile.Status, profile.ExitCode));
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal(("IDE0007", "consistency", "warn"), (warning.RuleId, warning.Kind, warning.Effect));
    }

    [Fact]
    public void WithAHabitButNoWarningOnEitherSide_WarningsIsNull()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]) });

        ProfileReport profile = BuildWithHabits([Finding("CA2100", "App/x.cs", 3)], change, Habits([]));

        Assert.Null(profile.Warnings);
    }

    [Fact]
    public void ABlockingFindingTheHabitDoesNotCover_StaysFailing()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]) });

        ProfileReport profile = BuildWithHabits([Finding("CA2100", "App/x.cs", 3)], change, Habits([HabitWarning("App/x.cs", 3, 9)]));

        Assert.Equal(("findings", 1), (profile.Status, profile.ExitCode));
        Assert.Equal("CA2100", Assert.Single(profile.Failing).RuleId);
        Assert.Equal("IDE0007", Assert.Single(profile.Warnings!).RuleId);
    }

    // IDE0008 is a warn rule in the kinds file and IDE0007 has no kind there (it would fail as unknown): the habit drops
    // both before the effect split (each starts inside a counted site), so neither fails nor warns; only the habit's own
    // warning is left.
    [Fact]
    public void FindingsOverACountedSiteOfTheHabit_AreDropped_WhateverTheirEffect()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 4)]) });

        ProfileReport profile = BuildWithHabits(
            [Finding("IDE0008", "App/x.cs", 3), Finding("IDE0007", "App/x.cs", 4)], change, Habits([HabitWarning("App/x.cs", 4, 3)]));

        Assert.Equal(("clean", 0), (profile.Status, profile.ExitCode));
        Assert.Empty(profile.Failing);
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal(("IDE0007", "habit", 4), (warning.RuleId, warning.Message, warning.StartLine));
    }

    // A changed line is not enough: line 2 is changed and its file has the var-vs-explicit habit, but the counter counted
    // no site there, so the analyzer finding stays (track C: when in doubt, report).
    [Fact]
    public void AFindingOfACoveredFamilyOnAChangedLineWithoutACountedSite_StaysFailing()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(2, 4)]) });

        ProfileReport profile = BuildWithHabits([Finding("IDE0007", "App/x.cs", 2)], change, Habits([]));

        Assert.Equal(("findings", 1), (profile.Status, profile.ExitCode));
        Assert.Equal(("IDE0007", 2), (Assert.Single(profile.Failing).RuleId, profile.Failing[0].StartLine));
    }

    [Fact]
    public void AFindingOfACoveredFamilyInAFileWithoutTheHabit_IsNotDropped()
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal)
        {
            ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
            ["App/y.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
        });

        ProfileReport profile = BuildWithHabits([Finding("IDE0007", "App/y.cs", 3)], change, Habits([]));

        Assert.Equal(("IDE0007", "App/y.cs"), (Assert.Single(profile.Failing).RuleId, profile.Failing[0].Path));
    }

    [Theory]
    [InlineData(5, 10, true)]
    [InlineData(5, 11, false)]
    [InlineData(4, 10, false)]
    public void AnIde1006Finding_IsDroppedOnlyOnTheExactDroppableSpan(int startColumn, int endColumn, bool dropped)
    {
        WorkingTreeChange change = Change(new(StringComparer.Ordinal) { ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]) });
        Finding finding = Finding("IDE1006", "App/x.cs", 3) with { StartColumn = startColumn, EndColumn = endColumn };

        ProfileReport profile = BuildWithHabits([finding], change, Habits([]));

        Assert.Equal(dropped ? 0 : 1, profile.Failing.Count);
    }

    private static ProfileFinding HabitWarning(string path, int line, int column)
        => new("IDE0007", "warning", "habit", path, line, column, line, column + 3, Kind: "consistency", Effect: "warn");

    // App/x.cs holds `var` (var-vs-explicit, counted sites at 3:5-3:8 and 4:3-4:8, none on line 2) and `underscore`
    // (field-prefix, one droppable site at 3:5-3:10).
    private static ProfileHabits Habits(ProfileFinding[] warnings)
    {
        FileHabitFamily varVsExplicit = new(
            "var-vs-explicit", ["IDE0007", "IDE0008"], "IDE0007", "var", 0.9, [new HabitSpan(3, 5, 3, 8), new HabitSpan(4, 3, 4, 8)], []);
        FileHabitFamily fieldPrefix = new("field-prefix", ["IDE1006"], "IDE1006", "underscore", 1.0, [new HabitSpan(3, 5, 3, 10)], []);
        return new ProfileHabits(
            warnings,
            new Dictionary<string, IReadOnlyList<FileHabitFamily>>(StringComparer.Ordinal)
            {
                ["App/x.cs"] = [varVsExplicit, fieldPrefix],
            });
    }

    // With the test kinds file: CA1010 warns, CA2100 blocks, IDE0008 warns, IDE0007 and IDE1006 have no kind (they fail).
    private static ProfileReport BuildWithHabits(Finding[] findings, WorkingTreeChange change, ProfileHabits habits)
    {
        CheckReport report = new(CheckStatus.Findings, findings.Length, [], findings, [], []);
        return ProfileReportBuilder.Build(report, change, "/repo", "0.0.0", "2026-01-01T00:00:00Z", kinds: _kinds, habits: habits);
    }

    private static Finding Finding(string rule, string path, int line, string[]? projects = null)
        => ProfileReportInputs.Finding(rule, path, line, 5, 10, projects ?? ["App"]);

    // A run a build error stopped: status "error", exit 2, and its one problem is SY-NOTBUILT.
    private static ProfileProblem AssertNotBuilt(ProfileReport profile)
    {
        AssertError(profile);
        ProfileProblem problem = Assert.Single(profile.Problems);
        Assert.Equal("SY-NOTBUILT", problem.Id);
        return problem;
    }

    // One finding on line 3 of App/x.cs, the one changed line.
    private static ProfileReport BuildOnTheChangedLine(string rule) => Build([Finding(rule, "App/x.cs", 3)], _lineThreeOfX);

    private static ProfileReport Build(Finding[] findings, WorkingTreeChange change, RuleKinds? kinds = null)
        => ProfileReportBuilder.Build(CheckOf(findings), change, "/repo", "0.0.0", "2026-01-01T00:00:00Z", kinds: kinds);
}
