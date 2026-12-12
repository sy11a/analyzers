using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Which recorded property values <see cref="BuildFileScanner.ScanBuildProp"/> reports as SY-BUILDPROP: a property the
/// repository must not record, a package property with another value than the policy's, a false-bypass property set
/// to false, an empty-or-true property with any other value, an AnalysisMode* value other than empty or All, and an
/// AnalysisLevel* value other than empty or the recorded AnalysisLevel. The temporary repository holds no build file,
/// so every finding falls back to the project file.
/// </summary>
public sealed class BuildFileScannerBuildPropTests : IDisposable
{
    private const string NotAppliedPrefix = "the package's Sy11a.Analyzers.globalconfig is not applied";

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    // A package consumer (the PackageReference makes the package present) recording the given properties; the
    // package is not applied (no trusted config), so the scan also reports that once, which Scan leaves out.
    private List<(string RuleId, string Message, string Path, int Line, int Column)> Scan(
        params (string Name, string Value)[] properties)
    {
        Dictionary<string, string> recorded = [with(StringComparer.OrdinalIgnoreCase)];
        foreach ((string name, string value) in properties)
        {
            recorded[name] = value;
        }

        CompiledProject project = new("App", "net10.0", "app.sarif", _repo.Combine("App.csproj"))
        {
            Properties = recorded,
            PackageReferences = ["Sy11a.Analyzers"],
        };
        CheckState state = new(_repo.Path, new TrustRoots(packagesRoot: string.Empty, netCoreRoot: string.Empty, sdkVersion: null),
            SelfPolicy: false, Tracked: TrackedFiles.Unavailable);
        BypassFileCache cache = new(_repo.Path, TrackedFiles.Unavailable, selfPolicy: false);
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups = [];

        BuildFileScanner.ScanBuildProp(state, project, cache, groups);

        Assert.Contains(groups.Values, a => a.Message.StartsWith(NotAppliedPrefix, StringComparison.Ordinal));
        return [.. groups.Values
            .Where(a => !a.Message.StartsWith(NotAppliedPrefix, StringComparison.Ordinal))
            .Select(a => (a.RuleId, a.Message, a.Path, a.StartLine, a.StartColumn))
            .OrderBy(f => f.Message, StringComparer.Ordinal),];
    }

    // The one finding a reported value gets: SY-BUILDPROP at the project file, line 1, column 1.
    private static (string, string, string, int, int) AtProjectFile(string message) =>
        ("SY-BUILDPROP", message + BypassScanner.SetOutsideRepoSuffix, "App.csproj", 1, 1);

    // A property the repository must not record is reported with any value.
    [Theory]
    [InlineData("ErrorLog", "x.sarif")]
    [InlineData("errorlog", "")]
    [InlineData("CscToolPath", "/opt/csc")]
    public void ADisallowedProperty_IsReportedWithAnyValue(string name, string value)
    {
        Assert.Equal(
            [AtProjectFile($"{name} is '{value}'; the repository must not record it; remove the line, or move to where the package sets it")],
            Scan((name, value)));
    }

    // A package property passes with the policy's value, compared case-insensitively.
    [Theory]
    [InlineData("TreatWarningsAsErrors", "true")]
    [InlineData("TreatWarningsAsErrors", "TRUE")]
    [InlineData("AnalysisLevel", "11.0-All")]
    [InlineData("GenerateDocumentationFile", "True")]
    public void APackagePropertyWithThePolicysValue_IsNoFinding(string name, string value) =>
        Assert.Empty(Scan((name, value)));

    // A package property with another value names the policy's value.
    [Theory]
    [InlineData("TreatWarningsAsErrors", "false", "true")]
    [InlineData("EnforceCodeStyleInBuild", "", "true")]
    [InlineData("AnalysisLevel", "latest", "11.0-all")]
    public void APackagePropertyWithAnotherValue_NamesThePolicysValue(string name, string value, string expected) =>
        Assert.Equal([AtProjectFile($"{name} is '{value}'; the policy sets '{expected}'")], Scan((name, value)));

    // A false-bypass property is reported only when it is false; the value is trimmed, so a padded false is still false.
    [Theory]
    [InlineData("RunAnalyzers", "false")]
    [InlineData("RunAnalyzersDuringBuild", "FALSE")]
    [InlineData("CodeAnalysisTreatWarningsAsErrors", " false ")]
    public void AFalseBypassPropertySetToFalse_IsReported(string name, string value) =>
        Assert.Equal([AtProjectFile($"{name} is '{value}'")], Scan((name, value)));

    [Theory]
    [InlineData("RunAnalyzers", "true")]
    [InlineData("RunAnalyzersDuringBuild", "")]
    [InlineData("CodeAnalysisTreatWarningsAsErrors", "no")]
    public void AFalseBypassPropertyWithAnyOtherValue_IsNoFinding(string name, string value) =>
        Assert.Empty(Scan((name, value)));

    // An empty-or-true property passes only when empty or exactly true (case-insensitive, untrimmed).
    [Theory]
    [InlineData("EnableNETAnalyzers", "")]
    [InlineData("EnableNETAnalyzers", "True")]
    [InlineData("GenerateMSBuildEditorConfigFile", "true")]
    public void AnEmptyOrTruePropertyThatIsEmptyOrTrue_IsNoFinding(string name, string value) =>
        Assert.Empty(Scan((name, value)));

    [Theory]
    [InlineData("EnableNETAnalyzers", "false")]
    [InlineData("EnableNETAnalyzers", " true")]
    [InlineData("GenerateMSBuildEditorConfigFile", "0")]
    public void AnEmptyOrTruePropertyWithAnyOtherValue_IsReported(string name, string value) =>
        Assert.Equal([AtProjectFile($"{name} is '{value}'")], Scan((name, value)));

    // Every AnalysisMode* property passes when empty or All, and is reported with any other value.
    [Theory]
    [InlineData("AnalysisMode", "")]
    [InlineData("AnalysisModeSecurity", "all")]
    [InlineData("analysismodeStyle", "All")]
    public void AnAnalysisModePropertyThatIsEmptyOrAll_IsNoFinding(string name, string value) =>
        Assert.Empty(Scan((name, value)));

    [Theory]
    [InlineData("AnalysisMode", "Minimum")]
    [InlineData("AnalysisModeSecurity", "None")]
    public void AnAnalysisModePropertyWithAnyOtherValue_IsReported(string name, string value) =>
        Assert.Equal([AtProjectFile($"{name} is '{value}'")], Scan((name, value)));

    // An AnalysisLevel* category passes when empty or equal to the recorded AnalysisLevel (case-insensitive).
    [Theory]
    [InlineData("AnalysisLevelStyle", "")]
    [InlineData("AnalysisLevelStyle", "11.0-all")]
    [InlineData("AnalysisLevelSecurity", "11.0-ALL")]
    public void AnAnalysisLevelCategoryThatIsEmptyOrTheRecordedLevel_IsNoFinding(string name, string value) =>
        Assert.Empty(Scan(("AnalysisLevel", "11.0-all"), (name, value)));

    [Fact]
    public void AnAnalysisLevelCategoryWithAnotherLevel_IsReported()
    {
        Assert.Equal(
            [AtProjectFile("AnalysisLevelStyle is '9.0'")],
            Scan(("AnalysisLevel", "11.0-all"), ("AnalysisLevelStyle", "9.0")));
    }

    // Without a recorded AnalysisLevel there is no level to agree with: only the empty value passes.
    [Fact]
    public void AnAnalysisLevelCategoryWithoutARecordedLevel_PassesOnlyWhenEmpty()
    {
        Assert.Equal([AtProjectFile("AnalysisLevelStyle is '10.0-all'")], Scan(("AnalysisLevelStyle", "10.0-all")));
        Assert.Empty(Scan(("AnalysisLevelStyle", string.Empty)));
    }

    // A property none of the lists names is never reported, whatever its value.
    [Theory]
    [InlineData("Nullable", "disable")]
    [InlineData("LangVersion", "preview")]
    public void AnUnlistedProperty_IsNoFinding(string name, string value) =>
        Assert.Empty(Scan((name, value)));

    // A value that spans lines is neutralised in the message, so it cannot break a report line.
    [Fact]
    public void AMultiLineValue_IsNeutralisedInTheMessage()
    {
        (string RuleId, string Message, string Path, int Line, int Column) finding = Assert.Single(Scan(("EnableNETAnalyzers", "true\nx")));

        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.StartsWith("EnableNETAnalyzers is 'true", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', finding.Message);
    }
}
