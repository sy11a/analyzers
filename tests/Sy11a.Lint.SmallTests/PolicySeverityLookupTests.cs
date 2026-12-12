using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The profile report shows the policy's severity for a finding (from the hash-verified shipped originals), not the demoted
/// level the build reported (0006 step 2, "findings never stop the build").
/// </summary>
public sealed class PolicySeverityLookupTests : IDisposable
{
    private const string Main = "is_global = true\nglobal_level = 100\ndotnet_analyzer_diagnostic.severity = error\n"
        + "dotnet_diagnostic.RCS1090.severity = none\ndotnet_diagnostic.CA1062.severity = none\ndotnet_diagnostic.CA1822.severity = suggestion\n";

    private const string TestProjects = "is_global = true\nglobal_level = 200\ndotnet_diagnostic.RCS1090.severity = error\n";

    private const string MainWithoutBulk = "is_global = true\nglobal_level = 100\ndotnet_diagnostic.CA1822.severity = none\n";

    private const string NotThePinnedVersion = "3.0.291";

    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    private readonly InjectLayout _layout = new();

    public void Dispose() => _layout.Dispose();

    private static BuildEvidence Evidence()
    {
        Dictionary<string, string> testProperties = new(StringComparer.Ordinal) { ["IsTestProject"] = "true" };
        Dictionary<string, string> tieredProperties = new(StringComparer.Ordinal) { ["Sy11aTestTier"] = "small" };
        Dictionary<string, string> plainProperties = new(StringComparer.Ordinal) { ["IsTestProject"] = "false", ["Sy11aTestTier"] = string.Empty };
        return EvidenceBuilder.Record(
        [
            EvidenceBuilder.Project("/r/App/App.csproj", "net10.0", [], plainProperties),
            EvidenceBuilder.Project("/r/Tests/Tests.csproj", "net10.0", [], testProperties),
            EvidenceBuilder.Project("/r/Support/Support.csproj", "net10.0", [], tieredProperties),
        ]);
    }

    // Lays the package out with the given original contents and takes the snapshot the pipeline takes.
    private InjectPolicy Snapshot(string main = Main, string? testProjects = TestProjects)
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        File.WriteAllText(sy11a.BuildTransitiveFiles[2], main);
        if (testProjects is not null)
        {
            File.WriteAllText(sy11a.BuildTransitiveFiles[3], testProjects);
        }

        return _layout.Policy(Path.Combine(_layout.TempRoot, "sy11a.inject.globalconfig"), "unused");
    }

    private PolicySeverityLookup Lookup(string main = Main, string? testProjects = TestProjects) =>
        PolicySeverityLookup.Build(Snapshot(main, testProjects), Evidence()) ?? throw Xunit.Sdk.FailException.ForFailure("the lookup was not built");

    [Theory]
    [InlineData("RCS1090", "Tests", "error")]
    [InlineData("RCS1090", "Support", "error")]
    [InlineData("RCS1090", "App", "none")]
    [InlineData("RCS1090", "Unknown", "none")]
    [InlineData("CA1062", "Tests", "none")]
    [InlineData("CA1822", "App", "suggestion")]
    [InlineData("CA1822", "Tests", "suggestion")]
    [InlineData("MA0099", "App", "error")]
    [InlineData("MA0099", "Tests", "error")]
    public void ForFinding_UsesTheTestProjectsLineInATestProject_ElseTheProductionLine_ElseTheBulkValue(string rule, string project, string expected) =>
        Assert.Equal(expected, Lookup().ForFinding(rule, [project], "warning"));

    [Fact]
    public void ForFinding_UsesTheTestProjectsLine_WhenAnyOfTheFindingsProjectsIsATestProject() =>
        Assert.Equal("error", Lookup().ForFinding("RCS1090", ["App", "Tests"], "warning"));

    [Theory]
    [InlineData("CS8602")]
    [InlineData("CS0168")]
    [InlineData("CS8032")]
    [InlineData("MSB3277")]
    [InlineData("NETSDK1138")]
    [InlineData("NU1701")]
    [InlineData("AD0001")]
    public void ForFinding_KeepsTheBuildLevel_ForACompilerBuildOrToolId(string rule) =>
        Assert.Equal("warning", Lookup().ForFinding(rule, ["App"], "warning"));

    [Fact]
    public void ForFinding_KeepsTheBuildLevel_WhenNeitherAnExplicitLineNorTheBulkValueApplies()
    {
        PolicySeverityLookup lookup = Lookup(MainWithoutBulk, testProjects: null);

        Assert.Equal("warning", lookup.ForFinding("MA0099", ["App"], "warning"));
        Assert.Equal("none", lookup.ForFinding("CA1822", ["App"], "warning"));
        Assert.Equal("info", lookup.ForFinding(string.Empty, ["App"], "info"));
    }

    [Fact]
    public void Build_ReturnsNull_WhenTheMainOriginalsHashChanged()
    {
        InjectPolicy inject = Snapshot();
        File.WriteAllText(_layout.Packages[0].BuildTransitiveFiles[2], Main + "dotnet_diagnostic.X1.severity = none\n");

        Assert.Null(PolicySeverityLookup.Build(inject, Evidence()));
    }

    [Fact]
    public void Build_ReturnsNull_WhenTheMainOriginalIsMissing()
    {
        InjectPolicy inject = Snapshot();
        File.Delete(_layout.Packages[0].BuildTransitiveFiles[2]);

        Assert.Null(PolicySeverityLookup.Build(inject, Evidence()));
    }

    [Fact]
    public void Build_ReturnsNull_WhenTheRunHasNoSy11aPackage()
    {
        _ = _layout.AddPackage("meziantou.analyzer", NotThePinnedVersion, ["analyzers/dotnet/cs/Meziantou.Analyzer.dll"], ["buildTransitive/Meziantou.props"]);
        InjectPolicy inject = _layout.Policy(Path.Combine(_layout.TempRoot, "sy11a.inject.globalconfig"), "unused");

        Assert.Null(PolicySeverityLookup.Build(inject, Evidence()));
    }

    [Fact]
    public void Build_DropsTheTestProjectsLayer_WhenThatOriginalsHashChanged()
    {
        InjectPolicy inject = Snapshot();
        File.WriteAllText(_layout.Packages[0].BuildTransitiveFiles[3], "dotnet_diagnostic.RCS1090.severity = none\n");

        PolicySeverityLookup lookup = PolicySeverityLookup.Build(inject, Evidence())!;

        // The test layer would have said "error"; without it the production line ("none") applies even in a test project.
        Assert.Equal("none", lookup.ForFinding("RCS1090", ["Tests"], "warning"));
        Assert.Equal("error", lookup.ForFinding("MA0099", ["Tests"], "warning"));
    }

    [Fact]
    public void Build_DropsTheTestProjectsLayer_WhenThatOriginalIsMissing()
    {
        InjectPolicy inject = Snapshot();
        File.Delete(_layout.Packages[0].BuildTransitiveFiles[3]);

        PolicySeverityLookup lookup = PolicySeverityLookup.Build(inject, Evidence())!;

        Assert.Equal("none", lookup.ForFinding("RCS1090", ["Tests"], "warning"));
    }

    // ---- the report ----

    private static Finding Raw(string rule, string path, int line, string level, params string[] projects) =>
        new(rule, level, "m", path, line, 5, line, 10, projects, ["net10.0"]);

    private static WorkingTreeChange Change()
    {
        return new("main", Sha, new ChangedLines(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["App/x.cs"] = new(WholeFile: false, [new ChangedLineRange(3, 3)]),
        }, NoRepositoryRoot.Value));
    }

    private static CheckReport ReportOf(params Finding[] findings) =>
        new(CheckStatus.Findings, findings.Length, [], findings, [], []);

    // RCS1090 has warn effect in the shipped policy (0006 step 4) and lands in `warnings`; CA1062 has no kind and stays failing.
    [Fact]
    public void ProfileReportBuilder_MapsTheLevelOfFailingWarningAndNearbyFindingsToThePolicySeverity()
    {
        PolicySeverityLookup lookup = Lookup();
        CheckReport report = ReportOf(
            Raw("RCS1090", "App/x.cs", 3, "warning", "Tests"),
            Raw("MA0099", "App/x.cs", 40, "warning", "App"),
            Raw("CA1062", "App/x.cs", 3, "warning", "App"));

        ProfileReport profile = ProfileReportBuilder.Build(report, Change(), "/repo", "0.0.0", "2026-01-01T00:00:00Z", verdicts: null, policySeverity: lookup);

        Assert.Equal(1, profile.ExitCode);
        Assert.Equal(("CA1062", "none"), (Assert.Single(profile.Failing).RuleId, profile.Failing[0].Level));
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal(("RCS1090", "error", "warn"), (warning.RuleId, warning.Level, warning.Effect));
        ProfileFinding nearby = Assert.Single(profile.Nearby);
        Assert.Equal(("MA0099", "error"), (nearby.RuleId, nearby.Level));
    }

    // RCS1090 in a production project maps to `none` (the main policy turns it off) and has warn effect: it is dropped from
    // the warnings and from nearby. CA1062 also maps to `none` but has no kind, so it blocks and stays failing.
    [Fact]
    public void ProfileReportBuilder_DropsAWarnFindingTheLookupMapsToNone_AndKeepsABlockingOne()
    {
        CheckReport report = ReportOf(
            Raw("RCS1090", "App/x.cs", 3, "warning", "App"),
            Raw("RCS1090", "App/x.cs", 40, "warning", "App"),
            Raw("CA1062", "App/x.cs", 3, "warning", "App"));

        ProfileReport profile = ProfileReportBuilder.Build(report, Change(), "/repo", "0.0.0", "2026-01-01T00:00:00Z", verdicts: null, policySeverity: Lookup());

        Assert.Null(profile.Warnings);
        Assert.Empty(profile.Nearby);
        ProfileFinding failing = Assert.Single(profile.Failing);
        Assert.Equal(("CA1062", "none"), (failing.RuleId, failing.Level));
        Assert.Equal(1, profile.ExitCode);
        Assert.Equal("findings", profile.Status);
    }

    [Fact]
    public void ProfileReportBuilder_WithoutALookup_KeepsTheWarnFindingTheLookupWouldDrop()
    {
        CheckReport report = ReportOf(
            Raw("RCS1090", "App/x.cs", 3, "warning", "App"),
            Raw("RCS1090", "App/x.cs", 40, "warning", "App"));

        ProfileReport profile = ProfileReportBuilder.Build(report, Change(), "/repo", "0.0.0", "2026-01-01T00:00:00Z");

        Assert.Equal("RCS1090", Assert.Single(profile.Warnings!).RuleId);
        Assert.Equal("RCS1090", Assert.Single(profile.Nearby).RuleId);
    }

    [Fact]
    public void ProfileReportBuilder_KeepsTheBuildLevelOfACompilerIdEvenWithALookup()
    {
        CheckReport report = ReportOf(Raw("CS0168", "App/x.cs", 3, "warning", "App"));

        ProfileReport profile = ProfileReportBuilder.Build(report, Change(), "/repo", "0.0.0", "2026-01-01T00:00:00Z", verdicts: null, policySeverity: Lookup());

        Assert.Equal("warning", Assert.Single(profile.Failing).Level);
    }

    [Fact]
    public void ProfileReportBuilder_WithoutALookup_LeavesEveryLevelAsTheBuildReportedIt()
    {
        CheckReport report = ReportOf(
            Raw("RCS1090", "App/x.cs", 3, "warning", "Tests"),
            Raw("MA0099", "App/x.cs", 40, "info", "App"));

        ProfileReport profile = ProfileReportBuilder.Build(report, Change(), "/repo", "0.0.0", "2026-01-01T00:00:00Z");

        Assert.Equal("warning", Assert.Single(profile.Warnings!).Level);
        Assert.Equal("info", Assert.Single(profile.Nearby).Level);
    }

    // ---- the profile layer (0006 step 4 plan item 16) ----

    // The profile's original (undemoted) severities, read from guard-checked text the way ProfileOverlayStep reads them.
    private const string ProfileText = "# r\ndotnet_diagnostic.RCS1090.severity = warning\n# r\ndotnet_diagnostic.ca1822.severity = None\n"
        + "# r\ndotnet_diagnostic.MA0099.severity = silent\n# r\ndotnet_diagnostic.CS8602.severity = none\n";

    private PolicySeverityLookup ProfileLookup() =>
        PolicySeverityLookup.Build(Snapshot(), Evidence(), ProfileGuard.Severities(ProfileText)) ?? throw Xunit.Sdk.FailException.ForFailure("the lookup was not built");

    [Theory]
    [InlineData("RCS1090", "Tests", "error")]
    [InlineData("RCS1090", "App", "warning")]
    [InlineData("CA1822", "App", "none")]
    [InlineData("CA1822", "Tests", "none")]
    [InlineData("MA0099", "App", "silent")]
    [InlineData("MA0099", "Tests", "silent")]
    [InlineData("CA1062", "App", "none")]
    [InlineData("MA0001", "App", "error")]
    public void ForFinding_WithAProfile_OrdersTestExplicitThenProfileThenMainExplicitThenBulk(string rule, string project, string expected) =>
        Assert.Equal(expected, ProfileLookup().ForFinding(rule, [project], "warning"));

    [Theory]
    [InlineData("CS8602")]
    [InlineData("AD0001")]
    [InlineData("NU1701")]
    public void ForFinding_WithAProfile_KeepsTheBuildLevelOfABuildId(string rule) =>
        Assert.Equal("warning", ProfileLookup().ForFinding(rule, ["App"], "warning"));

    [Fact]
    public void ForFinding_WithAProfile_MatchesTheProfilesIdsCaseInsensitively()
    {
        PolicySeverityLookup lookup = ProfileLookup();

        Assert.Equal("none", lookup.ForFinding("CA1822", ["App"], "warning"));
        Assert.Equal("silent", lookup.ForFinding("ma0099", ["App"], "warning"));
    }

    [Fact]
    public void ForFinding_WithAProfileButNoBulkValue_FallsBackToTheBuildLevelForAnIdTheProfileDoesNotName()
    {
        PolicySeverityLookup lookup = PolicySeverityLookup.Build(Snapshot(MainWithoutBulk, testProjects: null), Evidence(), ProfileGuard.Severities(ProfileText))!;

        Assert.Equal("silent", lookup.ForFinding("MA0099", ["App"], "warning"));
        Assert.Equal("warning", lookup.ForFinding("MA0001", ["App"], "warning"));
        Assert.Equal("none", lookup.ForFinding("CA1822", ["App"], "warning"));
    }

    [Fact]
    public void ProfileReportBuilder_WithAProfileLookup_ShowsTheProfilesSeverity()
    {
        CheckReport report = ReportOf(Raw("RCS1090", "App/x.cs", 3, "warning", "App"));

        ProfileReport profile = ProfileReportBuilder.Build(report, Change(), "/repo", "0.0.0", "2026-01-01T00:00:00Z", verdicts: null, policySeverity: ProfileLookup());

        // The profile's warning is a warn effect (0006 step 4): the finding moves from the failing list to the warnings.
        Assert.Empty(profile.Failing);
        ProfileFinding warning = Assert.Single(profile.Warnings!);
        Assert.Equal(("RCS1090", "warning"), (warning.RuleId, warning.Level));
    }
}
