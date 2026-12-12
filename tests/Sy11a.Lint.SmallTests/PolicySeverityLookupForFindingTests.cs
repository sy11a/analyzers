using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The order in which <see cref="PolicySeverityLookup.ForFinding"/> picks a finding's severity: the build level for a
/// compiler, build or tool id, then the test-project policy's explicit line in a test project, then the profile, then the
/// main policy's explicit line, then its bulk value, then the build level (0006 step 4 plan item 16).
/// </summary>
public sealed class PolicySeverityLookupForFindingTests : IDisposable
{
    private const string Main = "is_global = true\nglobal_level = 100\ndotnet_analyzer_diagnostic.severity = error\n"
        + "dotnet_diagnostic.RCS1090.severity = none\ndotnet_diagnostic.CA1822.severity = suggestion\n"
        + "dotnet_diagnostic.MA0051.severity = silent\n";

    private const string MainWithoutBulk = "is_global = true\nglobal_level = 100\ndotnet_diagnostic.CA1822.severity = none\n";

    private const string TestProjects = "is_global = true\nglobal_level = 200\ndotnet_diagnostic.RCS1090.severity = error\n"
        + "dotnet_diagnostic.MA0051.severity = warning\n";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-severity-lookup-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // App is a plain project; Tests, Platform and Tiered are test projects by each of the three markers; Blank has an
    // empty tier, which is not a marker. #1246 ruling 3: Tests' flag was " TRUE " and is "TRUE" now, since a padded flag
    // is no marker (MSBuild compares `'$(IsTestProject)' == 'true'` untrimmed): Padded is a plain project, while
    // PaddedTier is a test project, since the package reads the tier trimmed.
    private static BuildEvidence Evidence()
    {
        return EvidenceBuilder.Record(
        [
            EvidenceBuilder.Project("/r/App/App.csproj", "net10.0", [], Properties(("IsTestProject", "false"))),
            EvidenceBuilder.Project("/r/Tests/Tests.csproj", "net10.0", [], Properties(("IsTestProject", "TRUE"))),
            EvidenceBuilder.Project("/r/Padded/Padded.csproj", "net10.0", [], Properties(("IsTestProject", " true "), ("IsTestingPlatformApplication", "\ntrue\n"))),
            EvidenceBuilder.Project("/r/PaddedTier/PaddedTier.csproj", "net10.0", [], Properties(("Sy11aTestTier", " small "))),
            EvidenceBuilder.Project("/r/Platform/Platform.csproj", "net10.0", [], Properties(("IsTestingPlatformApplication", "true"))),
            EvidenceBuilder.Project("/r/Tiered/Tiered.csproj", "net10.0", [], Properties(("Sy11aTestTier", "small"))),
            EvidenceBuilder.Project("/r/Blank/Blank.csproj", "net10.0", [], Properties(("Sy11aTestTier", "  "))),
        ]);
    }

    private static Dictionary<string, string> Properties(params (string Name, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);

    // The sy11a.analyzers package with the given originals, snapshotted the way the pipeline snapshots it.
    private PolicySeverityLookup Lookup(
        string main = Main,
        string? testProjects = TestProjects,
        IReadOnlyDictionary<string, string>? profile = null)
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "buildTransitive")).FullName;
        string mainPath = Path.Combine(directory, "Sy11a.Analyzers.globalconfig");
        File.WriteAllText(mainPath, main);
        List<string> files = [mainPath];
        if (testProjects is not null)
        {
            string testProjectsPath = Path.Combine(directory, "Sy11a.Analyzers.TestProjects.globalconfig");
            File.WriteAllText(testProjectsPath, testProjects);
            files.Add(testProjectsPath);
        }

        ResolvedPackage package = new(new PolicyPackage("sy11a.analyzers", "1.2.3"), _root, files, []);
        (IReadOnlyDictionary<string, string> verified, IReadOnlySet<string> analyzers, IReadOnlySet<string> buildTransitive) =
            InjectPolicy.Snapshot([package]);
        InjectPolicy inject = new([package], Path.Combine(_root, "sy11a.inject.globalconfig"), "unused", _root, [], verified, analyzers, buildTransitive);

        return PolicySeverityLookup.Build(inject, Evidence(), profile)
            ?? throw Xunit.Sdk.FailException.ForFailure("the lookup was not built");
    }

    private static Dictionary<string, string> Profile()
    {
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["RCS1090"] = "warning",
            ["CA1822"] = "error",
            ["MA0099"] = "none",
        };
    }

    [Fact]
    public void AnEmptyRuleId_KeepsTheBuildLevel() =>
        Assert.Equal("info", Lookup(profile: Profile()).ForFinding(string.Empty, ["Tests"], "info"));

    [Theory]
    [InlineData("CS8602")]
    [InlineData("CS0168")]
    [InlineData("CS8032")]
    [InlineData("MSB3277")]
    [InlineData("NETSDK1138")]
    [InlineData("NU1701")]
    [InlineData("AD0001")]
    public void ACompilerBuildOrToolId_KeepsTheBuildLevel_EvenWithEveryLayerPresent(string rule)
    {
        PolicySeverityLookup lookup = Lookup(profile: new Dictionary<string, string>(StringComparer.Ordinal) { [rule] = "error" });

        Assert.Equal("warning", lookup.ForFinding(rule, ["Tests"], "warning"));
    }

    [Theory]
    [InlineData("CSX1")]
    [InlineData("CS")]
    [InlineData("MSB")]
    [InlineData("NUX1")]
    public void AnIdThatOnlyLooksLikeABuildPrefix_IsAnAnalyzerFinding(string rule) =>
        Assert.Equal("error", Lookup().ForFinding(rule, ["App"], "warning"));

    [Theory]
    [InlineData("Tests")]
    [InlineData("Platform")]
    [InlineData("Tiered")]
    [InlineData("PaddedTier")] // U9 guard (#1246 ruling 3): the tier is read trimmed, as the package reads it
    public void InATestProject_TheTestProjectsLineWinsOverTheProfileAndTheMainLine(string project) =>
        Assert.Equal("error", Lookup(profile: Profile()).ForFinding("RCS1090", [project], "info"));

    [Fact]
    public void InATestProject_TheTestProjectsLineWins_WithoutAProfile() =>
        Assert.Equal("warning", Lookup().ForFinding("MA0051", ["Tests"], "info"));

    [Fact]
    public void InATestProject_ARuleTheTestProjectsFileDoesNotName_FallsToTheProfile() =>
        Assert.Equal("error", Lookup(profile: Profile()).ForFinding("CA1822", ["Tests"], "info"));

    [Fact]
    public void InATestProject_ARuleNeitherTheTestProjectsFileNorTheProfileNames_FallsToTheMainLine() =>
        Assert.Equal("silent", Lookup(testProjects: "is_global = true\n", profile: Profile()).ForFinding("MA0051", ["Tests"], "info"));

    [Fact]
    public void InATestProject_WithoutATestProjectsFile_TheProfileAndTheMainLineApply()
    {
        PolicySeverityLookup lookup = Lookup(testProjects: null, profile: Profile());

        Assert.Equal("warning", lookup.ForFinding("RCS1090", ["Tests"], "info"));
        Assert.Equal("silent", lookup.ForFinding("MA0051", ["Tests"], "info"));
    }

    [Theory]
    [InlineData("App")]
    [InlineData("Blank")]
    [InlineData("Unknown")]
    [InlineData("Padded")] // U9 (#1246 ruling 3): a padded test flag picks no test severity
    public void OutsideATestProject_TheTestProjectsLineDoesNotApply_SoTheProfileWins(string project) =>
        Assert.Equal("warning", Lookup(profile: Profile()).ForFinding("RCS1090", [project], "info"));

    [Theory]
    [InlineData("App")]
    [InlineData("Blank")]
    [InlineData("Unknown")]
    public void OutsideATestProject_WithoutAProfile_TheMainLineWins(string project) =>
        Assert.Equal("none", Lookup().ForFinding("RCS1090", [project], "info"));

    [Fact]
    public void AnyTestProjectAmongTheFindingsProjects_MakesItATestFinding()
    {
        PolicySeverityLookup lookup = Lookup();

        Assert.Equal("error", lookup.ForFinding("RCS1090", ["App", "Unknown", "Tests"], "info"));
        Assert.Equal("error", lookup.ForFinding("RCS1090", ["Tiered", "App"], "info"));
        Assert.Equal("none", lookup.ForFinding("RCS1090", ["App", "Blank", "Unknown"], "info"));
    }

    [Fact]
    public void AFindingWithNoProjects_IsNotATestFinding() =>
        Assert.Equal("none", Lookup().ForFinding("RCS1090", [], "info"));

    [Fact]
    public void TheProfileWinsOverTheMainLineAndTheBulkValue()
    {
        PolicySeverityLookup lookup = Lookup(profile: Profile());

        Assert.Equal("error", lookup.ForFinding("CA1822", ["App"], "info"));
        Assert.Equal("none", lookup.ForFinding("MA0099", ["App"], "info"));
    }

    [Fact]
    public void ARuleTheProfileDoesNotName_FallsToTheMainLine_ThenTheBulkValue()
    {
        PolicySeverityLookup lookup = Lookup(profile: Profile());

        Assert.Equal("silent", lookup.ForFinding("MA0051", ["App"], "info"));
        Assert.Equal("error", lookup.ForFinding("MA0001", ["App"], "info"));
    }

    [Fact]
    public void TheMainLineIsMatchedWithoutRegardToCase() =>
        Assert.Equal("suggestion", Lookup().ForFinding("ca1822", ["App"], "info"));

    [Fact]
    public void AnUnknownRule_GetsTheBulkValue() =>
        Assert.Equal("error", Lookup().ForFinding("XYZ0001", ["Tests"], "info"));

    [Fact]
    public void AnUnknownRule_WithoutABulkValue_KeepsTheBuildLevel()
    {
        PolicySeverityLookup lookup = Lookup(MainWithoutBulk, testProjects: null, profile: Profile());

        Assert.Equal("info", lookup.ForFinding("XYZ0001", ["App"], "info"));
        Assert.Equal("info", lookup.ForFinding("XYZ0001", ["Tests"], "info"));
        Assert.Equal("none", lookup.ForFinding("MA0099", ["App"], "info"));
        Assert.Equal("error", lookup.ForFinding("CA1822", ["App"], "info"));
    }
}
