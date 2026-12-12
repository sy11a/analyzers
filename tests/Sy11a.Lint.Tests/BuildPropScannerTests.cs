using Sy11a.Gate;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.TestRepo;

namespace Sy11a.Lint.Tests;

public sealed class BuildPropScannerTests : IDisposable
{
    private const string Outside = FindingFormat.OutsideSuffix;

    private static readonly (string Name, string Value)[] _policy =
    [
        ("AnalysisLevel", "11.0-all"),
        ("EnforceCodeStyleInBuild", "true"),
        ("TreatWarningsAsErrors", "true"),
        ("GenerateDocumentationFile", "true"),
    ];

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    // The package's own globalconfig at the trusted cache location (the audited version, hash-equal).
    private string PackageConfigOutside => _repo.MainConfigPath;

    // What a healthy package consumer records, plus the policy values and the test's overrides.
    private Dictionary<string, string> HealthyWith(params (string Name, string Value)[] overrides)
    {
        Dictionary<string, string> properties = _repo.HealthyProperties();
        foreach ((string name, string value) in _policy.Concat(overrides))
        {
            properties[name] = value;
        }

        return properties;
    }

    // A build that records no package at all (only the audited SDK so SY-SDK stays quiet).
    private static Dictionary<string, string> BareWith(params (string Name, string Value)[] overrides)
    {
        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Sy11aSdkDirVersion"] = AuditedSdk.Version,
        };
        foreach ((string name, string value) in _policy.Concat(overrides))
        {
            properties[name] = value;
        }

        return properties;
    }

    private CheckReport Scan(string[] configFiles, params (string Name, string Value)[] overrides) =>
        ScanImporting(configFiles, [], overrides);

    // #1246 ruling 1: the build recorded the project importing `imports` (repository-relative) after the SDK's targets.
    private CheckReport ScanImporting(string[] configFiles, string[] imports, params (string Name, string Value)[] overrides)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            Properties = HealthyWith(overrides),
            ConfigFiles = configFiles,
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
            IntermediateDirectories = [_repo.FullPath("src/App/obj")],
            Imports = EvidenceBuilder.Imports([EvidenceBuilder.SdkImport, .. imports.Select(i => _repo.FullPath(i))]),
        });
        return _repo.Build();
    }

    private CheckReport Scan(params (string Name, string Value)[] overrides) => Scan([PackageConfigOutside], overrides);

    private CheckReport ScanBare(string[] configFiles, params (string Name, string Value)[] overrides)
    {
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            Properties = BareWith(overrides),
            ConfigFiles = configFiles,
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
        });
        return _repo.Build();
    }

    private static string Element(string name, string value) => $"    <{name}>{value}</{name}>";

    [Theory]
    [InlineData("TreatWarningsAsErrors", "false", "TreatWarningsAsErrors is 'false'; the policy sets 'true'")]
    [InlineData("AnalysisLevel", "latest-recommended", "AnalysisLevel is 'latest-recommended'; the policy sets '11.0-all'")]
    [InlineData("EnforceCodeStyleInBuild", "false", "EnforceCodeStyleInBuild is 'false'; the policy sets 'true'")]
    [InlineData("GenerateDocumentationFile", "false", "GenerateDocumentationFile is 'false'; the policy sets 'true'")]
    [InlineData("RunAnalyzers", "false", "RunAnalyzers is 'false'")]
    [InlineData("RunAnalyzersDuringBuild", "false", "RunAnalyzersDuringBuild is 'false'")]
    [InlineData("EnableNETAnalyzers", "false", "EnableNETAnalyzers is 'false'")]
    [InlineData("CodeAnalysisTreatWarningsAsErrors", "false", "CodeAnalysisTreatWarningsAsErrors is 'false'")]
    [InlineData("AnalysisMode", "Minimum", "AnalysisMode is 'Minimum'")]
    [InlineData("AnalysisModeStyle", "Default", "AnalysisModeStyle is 'Default'")]
    [InlineData("AnalysisLevelStyle", "9.0", "AnalysisLevelStyle is '9.0'")]
    [InlineData("AnalysisLevelSecurity", "latest", "AnalysisLevelSecurity is 'latest'")]
    public void WeakeningProperty_IsAFindingAtItsBuildFileLine(string name, string value, string message)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element(name, value)));

        CheckReport report = Scan((name, value));

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(message, finding.Message);
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
    }

    [Theory]
    [InlineData("False ")]
    [InlineData("True ")] // moved from the EmptyOrTrue row by #1246 ruling 3: the SDK's `== 'true'` is untrimmed, so a padded true writes no editorconfig
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("no")]
    [InlineData("$(Something)")]
    public void EditorConfigGeneratorSwitch_NotEmptyOrTrue_IsAFindingAtItsBuildFileLine(string value) =>
        AssertEmptyOrTrueSwitchIsAFindingAtItsElement("GenerateMSBuildEditorConfigFile", value);

    // Fails on 78e632bb (#1246 review, minor 2): EnableNETAnalyzers was in the false-bypass set, so only a trimmed
    // `false` was a finding; the SDK adds NetAnalyzers only on an exact `== 'true'`, so these values drop them too.
    [Theory]
    [InlineData(" true ")]
    [InlineData("no")]
    [InlineData("0")]
    [InlineData("$(Something)")]
    public void NetAnalyzersSwitch_NotEmptyOrTrue_IsAFindingAtItsBuildFileLine(string value) =>
        AssertEmptyOrTrueSwitchIsAFindingAtItsElement("EnableNETAnalyzers", value);

    // A switch the SDK honours only empty or exact `true`, set to `value` in Directory.Build.props, is one SY-BUILDPROP at its element.
    private void AssertEmptyOrTrueSwitchIsAFindingAtItsElement(string name, string value)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element(name, value)));

        Finding finding = Assert.Single(Scan((name, value)).Findings);

        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.StartsWith(name + " is '", finding.Message, StringComparison.Ordinal);
        Assert.Contains(value.Trim(), finding.Message, StringComparison.Ordinal);
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("")]
    [InlineData("true")]
    [InlineData("TRUE")]
    public void EditorConfigGeneratorSwitch_EmptyOrTrue_IsClean(string value) =>
        AssertEmptyOrTrueSwitchIsClean("GenerateMSBuildEditorConfigFile", value);

    [Theory]
    [InlineData("")]
    [InlineData("true")]
    [InlineData("TRUE")]
    public void NetAnalyzersSwitch_EmptyOrTrue_IsClean(string value) =>
        AssertEmptyOrTrueSwitchIsClean("EnableNETAnalyzers", value);

    private void AssertEmptyOrTrueSwitchIsClean(string name, string value)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element(name, value)));

        CheckReport report = Scan((name, value));

        Assert.Empty(report.Findings);
    }

    [Fact]
    public void PackageConfigInsideTheRepository_IsAnOrdinaryFileAndDoesNotCountAsApplied()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("RunAnalyzers", "false")));
        string config = _repo.FullPath("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig");

        CheckReport report = Scan([config], ("RunAnalyzers", "false"));

        Assert.Equal(2, report.Findings.Count);
        Assert.All(report.Findings, f => Assert.Equal("SY-BUILDPROP", f.RuleId));
        Finding notApplied = Assert.Single(report.Findings, f => f.Message == NotApplied);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(notApplied));
        Finding runAnalyzers = Assert.Single(report.Findings, f => f.Message is "RunAnalyzers is 'false'");
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(runAnalyzers));
    }

    [Fact]
    public void PackageValues_AreNotFindings()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            Element("TreatWarningsAsErrors", "true"),
            Element("AnalysisLevel", "11.0-all")));

        CheckReport report = Scan(
            ("AnalysisMode", string.Empty),
            ("AnalysisModeStyle", "All"),
            ("AnalysisLevelStyle", "11.0-all"),
            ("AnalysisLevelDesign", string.Empty),
            ("RunAnalyzers", "true"),
            ("RunAnalyzersDuringBuild", string.Empty),
            ("EnableNETAnalyzers", "true"),
            ("CodeAnalysisTreatWarningsAsErrors", string.Empty));

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Fact]
    public void ValuesCompareCaseInsensitively()
    {
        CheckReport report = Scan(
            ("TreatWarningsAsErrors", "TRUE"),
            ("AnalysisLevel", "11.0-ALL"),
            ("AnalysisMode", "all"),
            ("RunAnalyzers", "True"));

        Assert.Empty(report.Findings);
    }

    [Fact]
    public void FalseInDifferentCase_IsStillAFinding()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("RunAnalyzers", "False")));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "False")).Findings);

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("buildTransitive/Other.globalconfig")]
    [InlineData("Sy11a.Analyzers.globalconfig")]
    [InlineData("src/Sy11a.Analyzers.globalconfig")]
    public void WithoutThePackageGlobalConfig_NothingIsChecked(string config)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("TreatWarningsAsErrors", "false")));

        CheckReport report = ScanBare([_repo.FullPath(config)], ("TreatWarningsAsErrors", "false"), ("RunAnalyzers", "false"));

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Fact]
    public void WithoutAnyConfigFile_NothingIsChecked()
    {
        CheckReport report = ScanBare([], ("TreatWarningsAsErrors", "false"));

        Assert.Empty(report.Findings);
    }

    private const string NotApplied = "the package's Sy11a.Analyzers.globalconfig is not applied";

    private string PackageAnalyzerOutside(string folder) =>
        Path.Combine(_repo.Outside, folder, "0.5.0", "analyzers", "dotnet", "cs", "Sy11a.Analyzers.dll");

    private CheckReport ScanPresentBy(Func<CompiledProject, CompiledProject> presence, params (string Name, string Value)[] overrides)
    {
        _ = _repo.AddBare("App", "net10.0", p => presence(p with
        {
            Properties = BareWith(overrides),
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
            AdditionalFiles = [Path.Combine(_repo.PackageDir, TestRepo.ProductionListName)],
        }));
        return _repo.Build();
    }

    [Theory]
    [InlineData("Sy11a.Analyzers")]
    [InlineData("sy11a.analyzers")]
    [InlineData("SY11A.ANALYZERS")]
    public void PackageReferenceWithoutTheGlobalConfig_IsOneFindingAtTheProjectFile(string name)
    {
        CheckReport report = ScanPresentBy(p => p with { PackageReferences = ["Other", name] });

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(NotApplied, finding.Message);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.Equal(1, report.ExitCode);
    }

    [Theory]
    [InlineData("sy11a.analyzers")]
    [InlineData("Sy11a.Analyzers")]
    [InlineData("SY11A.ANALYZERS")]
    public void AnalyzerUnderThePackageFolder_DoesNotMakeThePackagePresent(string folder)
    {
        // Changed by design (M4 fix 3+): look-alike analyzers and configs no longer count as the package.
        CheckReport report = ScanPresentBy(p => p with { Analyzers = [PackageAnalyzerOutside(folder)] }, ("RunAnalyzers", "false"));

        Assert.Empty(report.Findings);
    }

    [Fact]
    public void PackageReferenceWithTheGlobalConfig_IsNotAFinding()
    {
        CheckReport report = Scan();

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Fact]
    public void GlobalConfigAlone_DoesNotMakeThePackagePresent()
    {
        // Changed by design: presence is a recorded Sy11aAnalyzersVersion or a PackageReference, never a file name.
        CheckReport report = ScanPresentBy(p => p with { ConfigFiles = [PackageConfigOutside] }, ("RunAnalyzers", "false"));

        Assert.Empty(report.Findings);
    }

    [Fact]
    public void RecordedVersionAlone_PutsThePackagePresentAndTheTrustedConfigAppliesIt()
    {
        CheckReport report = ScanPresentBy(
            p => p with
            {
                Properties = HealthyWith(("RunAnalyzers", "false")),
                ConfigFiles = [PackageConfigOutside],
                Analyzers = [.. _repo.HealthyAnalyzers()],
            });

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("RunAnalyzers is 'false'" + Outside, finding.Message);
    }

    [Fact]
    public void PackagePresentWithoutTheGlobalConfig_StillChecksTheProperties()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("TreatWarningsAsErrors", "false")));

        CheckReport report = ScanPresentBy(
            p => p with { PackageReferences = ["Sy11a.Analyzers"] },
            ("TreatWarningsAsErrors", "false"),
            ("RunAnalyzers", "false"));

        Assert.Equal(3, report.Findings.Count);
        Finding notApplied = Assert.Single(report.Findings, f => f.Message == NotApplied);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(notApplied));
        Finding treat = Assert.Single(report.Findings, f => f.Message.StartsWith("TreatWarningsAsErrors", StringComparison.Ordinal));
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(treat));
        Finding analyzers = Assert.Single(report.Findings, f => f.Message.StartsWith("RunAnalyzers", StringComparison.Ordinal));
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(analyzers));
        Assert.All(report.Findings, f => Assert.Equal("SY-BUILDPROP", f.RuleId));
    }

    [Fact]
    public void PackageNotPresent_HasNoBuildPropFindingAtAll()
    {
        CheckReport report = ScanPresentBy(
            p => p with
            {
                PackageReferences = ["Sy11a.Analyzers.Extra", "Sy11a", "Other"],
                Analyzers = [PackageAnalyzerOutside("other"), Path.Combine(_repo.Outside, "other", "Sy11a.Analyzers.dll")],
                ConfigFiles = [_repo.FullPath("buildTransitive/Other.globalconfig")],
            },
            ("TreatWarningsAsErrors", "false"),
            ("RunAnalyzers", "false"));

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Fact]
    public void PackageAbsentWithNoReferencesAtAll_HasNoBuildPropFinding()
    {
        CheckReport report = ScanPresentBy(p => p, ("RunAnalyzers", "false"));

        Assert.Empty(report.Findings);
    }

    [Fact]
    public void RunAnalyzers_DoesNotMatchARunAnalyzersDuringBuildLine()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("RunAnalyzersDuringBuild", "false")));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "false")).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.Equal("RunAnalyzers is 'false'" + Outside, finding.Message);
    }

    [Fact]
    public void BothRunAnalyzersProperties_AreFoundOnTheirOwnLines()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            Element("RunAnalyzersDuringBuild", "false"),
            Element("RunAnalyzers", "false")));

        CheckReport report = Scan(("RunAnalyzers", "false"), ("RunAnalyzersDuringBuild", "false"));

        Assert.Equal(2, report.Findings.Count);
        Finding analyzers = Assert.Single(report.Findings, f => f.Message is "RunAnalyzers is 'false'");
        Finding duringBuild = Assert.Single(report.Findings, f => f.Message is "RunAnalyzersDuringBuild is 'false'");
        Assert.Equal("Directory.Build.props:4:5", FindingFormat.Where(analyzers));
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(duringBuild));
    }

    [Fact]
    public void NoBuildFileLine_IsAFindingAtTheProjectFileWithTheSuffix()
    {
        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.Equal("TreatWarningsAsErrors is 'false'; the policy sets 'true'" + Outside, finding.Message);
    }

    [Fact]
    public void ProjectFileOutsideTheRepository_KeepsItsAbsolutePath()
    {
        string project = _repo.OutsidePath("App.csproj");
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            Properties = HealthyWith(("RunAnalyzers", "false")),
            ConfigFiles = [PackageConfigOutside],
            ProjectPath = project,
        });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(project.Replace('\\', '/') + ":1:1", FindingFormat.Where(finding));
        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullProjectPath_FallsBackToTheProjectName()
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            Properties = HealthyWith(("RunAnalyzers", "false")),
            ConfigFiles = [PackageConfigOutside],
            ProjectPath = null,
        });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.EndsWith("App", finding.Path, StringComparison.Ordinal);
        Assert.Equal(1, finding.StartLine);
        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LineWithTheAllowedValue_IsNotALocation()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("TreatWarningsAsErrors", "true")));
        _ = _repo.WriteSource("src/App/App.csproj", PropsWith(Element("TreatWarningsAsErrors", "false")));

        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("src/App/App.csproj:3:5", FindingFormat.Where(finding));
        Assert.DoesNotContain(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyAllowedLines_LeaveTheProjectFileFallbackOnce()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("TreatWarningsAsErrors", "true")));
        _ = _repo.WriteSource("src/App/App.csproj", PropsWith(Element("TreatWarningsAsErrors", "True")));

        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AnalysisMode", "All", "Minimum")]
    [InlineData("AnalysisMode", "", "Minimum")]
    [InlineData("AnalysisLevelStyle", "11.0-all", "9.0")]
    public void LineWithAnAllowedValue_IsNotALocationForTheOtherProperty(string name, string allowed, string actual)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element(name, allowed)));

        Finding finding = Assert.Single(Scan((name, actual)).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void BuildFileNamedLikeThePackagesOwn_IsAnOrdinaryLocation()
    {
        // Changed by design: there is no location exemption for the package's own build files
        // outside --self-policy (and with it only for the three package-set names).
        _ = _repo.WriteSource("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props",
            PropsWith(Element("TreatWarningsAsErrors", "false")));

        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.props:3:5", FindingFormat.Where(finding));
    }

    // The one finding of a build recording `name` as false, whose Directory.Build.props spells `name` over three lines
    // with `text` on the middle one.
    private Finding MultiLineElementFinding(string name, string text)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <" + name + ">", "      " + text, "    </" + name + ">"));
        return Assert.Single(Scan((name, "false")).Findings);
    }

    [Fact]
    public void MultiLineElement_LocatesTheOpeningLine()
    {
        Finding finding = MultiLineElementFinding("RunAnalyzers", "false");

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        Assert.DoesNotContain(Outside, finding.Message, StringComparison.Ordinal);
    }

    // Flipped by #1246 ruling 3: the multi-line value is "\n      true\n    " to MSBuild, untrimmed, so not the policy's true;
    // its element is a location now (the project file's 1:1 before, when the scan compared the trimmed form).
    [Fact]
    public void MultiLineElementWithTheAllowedValue_IsALocation() =>
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(MultiLineElementFinding("TreatWarningsAsErrors", "true")));

    // ---- #1246 ruling 3: a recorded value is compared untrimmed, as MSBuild compares it in a Condition ----

    // U2, U3, U4: a padded safe value is not safe; the finding is at the element and its message shows the value with a
    // line break neutralised. `file` is the element's text as written, `recorded` the value MSBuild evaluated.
    [Theory]
    [InlineData("EnforceCodeStyleInBuild", " true ", " true ", "EnforceCodeStyleInBuild is ' true '; the policy sets 'true'")]
    [InlineData("EnforceCodeStyleInBuild", "\n  true\n", "\n  true\n", "EnforceCodeStyleInBuild is '\\u000A  true\\u000A'; the policy sets 'true'")]
    [InlineData("EnforceCodeStyleInBuild", "&#32;true", " true", "EnforceCodeStyleInBuild is ' true'; the policy sets 'true'")]
    [InlineData("EnforceCodeStyleInBuild", " true", " true", "EnforceCodeStyleInBuild is ' true'; the policy sets 'true'")]
    [InlineData("GenerateMSBuildEditorConfigFile", " true ", " true ", "GenerateMSBuildEditorConfigFile is ' true '")]
    [InlineData("AnalysisMode", " All ", " All ", "AnalysisMode is ' All '")]
    [InlineData("AnalysisLevelSecurity", " 11.0-all ", " 11.0-all ", "AnalysisLevelSecurity is ' 11.0-all '")]
    public void APaddedSafeRecordedValue_IsAFindingAtItsElement(string name, string file, string recorded, string message)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element(name, file)));

        Finding finding = Assert.Single(Scan((name, recorded)).Findings);

        Assert.Equal(("SY-BUILDPROP", message), (finding.RuleId, finding.Message));
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // G1, guard: the false that disables the analyzers PRODUCES the finding, so it is matched trimmed and a padded one
    // stays a finding (the strict side).
    [Fact]
    public void APaddedRecordedFalse_IsStillAFindingAtItsElement()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("RunAnalyzers", " false ")));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", " false ")).Findings);

        Assert.Equal("RunAnalyzers is ' false '", finding.Message);
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // M1: a multi-line value cannot break a report line; its line breaks are shown as \u000A.
    [Fact]
    public void AMultiLineRecordedValue_IsNeutralisedInTheMessage()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <AnalysisMode>", "      Minimum", "    </AnalysisMode>"));

        Finding finding = Assert.Single(Scan(("AnalysisMode", "\n      Minimum\n    ")).Findings);

        Assert.Equal("AnalysisMode is '\\u000A      Minimum\\u000A    '", finding.Message);
        Assert.DoesNotContain("\n", finding.Message, StringComparison.Ordinal);
    }

    // ---- #1246 ruling 1: the in-repository files the project imported are build files of the run ----

    // P1: a file with another name than the walk looks for, imported by the project, is the element's location; base
    // fell back to the project file, said to be set outside.
    [Fact]
    public void AnImportedFileWithAnotherName_IsTheLocationOfItsElement()
    {
        _ = _repo.WriteSource("eng/policy.msbuild", PropsWith(Element("TreatWarningsAsErrors", "false")));

        Finding finding = Assert.Single(ScanImporting([PackageConfigOutside], ["eng/policy.msbuild"], ("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("TreatWarningsAsErrors is 'false'; the policy sets 'true'", finding.Message);
        Assert.Equal("eng/policy.msbuild:3:5", FindingFormat.Where(finding));
    }

    // P2: a tracked file under a directory the walk skips (artifacts/), imported by the project, is the location too.
    [Fact]
    public async Task AnImportedTrackedFileUnderASkippedDirectory_IsTheLocationOfItsElementAsync()
    {
        string policy = _repo.WriteSource("artifacts/policy.props", PropsWith(Element("TreatWarningsAsErrors", "false")));
        await _repo.TrackAsync(policy);

        Finding finding = Assert.Single(ScanImporting([PackageConfigOutside], ["artifacts/policy.props"], ("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("TreatWarningsAsErrors is 'false'; the policy sets 'true'", finding.Message);
        Assert.Equal("artifacts/policy.props:3:5", FindingFormat.Where(finding));
    }

    // P3, guard: restore's untracked obj/<P>.csproj.nuget.g.props sets NuGetPackageRoot, a gate token; it is build output,
    // so importing it adds no build file (else every project would get a SY-BUILDPROP there).
    [Fact]
    public async Task AnImportedUntrackedRestoreFileUnderObj_IsNoBuildFileAsync()
    {
        string props = _repo.WriteSource("Directory.Build.props", PropsWith());
        _ = _repo.WriteSource("src/App/obj/App.csproj.nuget.g.props", PropsWith(Element("NuGetPackageRoot", "/home/u/.nuget/packages/")));
        await _repo.TrackAsync(props);

        CheckReport report = ScanImporting([PackageConfigOutside], ["src/App/obj/App.csproj.nuget.g.props"]);

        Assert.Empty(report.Findings);
    }

    // P4: the stop-gap scan reads the imported file too, so a gate token there is reported at its line; base saw no file.
    [Fact]
    public void AGateTokenInAnImportedFileWithAnotherName_IsAFindingAtItsLine()
    {
        _ = _repo.WriteSource("eng/policy.msbuild", PropsWith(Element("Sy11aLintRunDir", "x")));

        Finding finding = Assert.Single(ScanImporting([PackageConfigOutside], ["eng/policy.msbuild"]).Findings);

        Assert.Equal("Sy11aLintRunDir is a gate token; remove the element", finding.Message);
        Assert.Equal("eng/policy.msbuild:3:6", FindingFormat.Where(finding));
    }

    // An element whose name is the last thing on its line is a legal element MSBuild evaluates. Fails on 922c407c: the
    // indexer dropped the name at the end of the line, so the finding fell back to the project file.
    [Fact]
    public void ElementNameAtTheEndOfItsLine_IsAFindingAtThatLine()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <TreatWarningsAsErrors",
            "      >false</TreatWarningsAsErrors>"));

        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        Assert.DoesNotContain(Outside, finding.Message, StringComparison.Ordinal);
    }

    // The text of an element whose open tag ends on a later line is read. Fails on 7e0215a1: the text was empty, an
    // allowed value for RunAnalyzers, so the finding fell back to the project file.
    [Fact]
    public void SplitOpenTagWithTheForbiddenValue_IsAFindingAtTheElement()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <RunAnalyzers",
            "      >false</RunAnalyzers>"));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "false")).Findings);

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        Assert.DoesNotContain(Outside, finding.Message, StringComparison.Ordinal);
    }

    // Fails on 7e0215a1: the empty text is not the policy's 'true', so the allowed line was a false finding.
    [Fact]
    public void SplitOpenTagWithTheAllowedValue_IsNotALocation()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <TreatWarningsAsErrors",
            "      >true</TreatWarningsAsErrors>"));

        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    // A '>' inside a quoted attribute value does not end the open tag, also when the value runs over the line break.
    // Fails on 7e0215a1 (the text was empty, the finding fell back to the project file).
    [Theory]
    [InlineData("      Condition=\"'$(X)' > '1'\"")]
    [InlineData("      Condition='$(X) > 1'")]
    [InlineData("      Condition=\"'$(X)'\n        > '1'\"")]
    public void SplitOpenTagWithAQuotedGreaterThan_ReadsTheTextAfterTheTag(string attributeLines)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            ["    <RunAnalyzers", .. attributeLines.Split('\n'), "      >false</RunAnalyzers>"]));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "false")).Findings);

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // A self-closing element has no text whether its '/>' is on the line of its name or a later one: RunAnalyzers
    // with no text is allowed (the project-file fallback), TreatWarningsAsErrors with no text is a finding at its line.
    [Theory]
    [InlineData("RunAnalyzers", "    <RunAnalyzers />", "src/App/App.csproj:1:1")]
    [InlineData("RunAnalyzers", "    <RunAnalyzers\n      />\n    <Description>false</Description>",
        "src/App/App.csproj:1:1")]
    [InlineData("TreatWarningsAsErrors", "    <TreatWarningsAsErrors />", "Directory.Build.props:3:5")]
    [InlineData("TreatWarningsAsErrors", "    <TreatWarningsAsErrors\n      />\n    <Description>true</Description>",
        "Directory.Build.props:3:5")]
    public void SelfClosingElement_HasNoTextOnOneLineOrSplit(string name, string lines, string where)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(lines.Split('\n')));

        Finding finding = Assert.Single(Scan((name, "false")).Findings);

        Assert.Equal(where, FindingFormat.Where(finding));
    }

    // The text on lines after the split open tag's '>' is joined like the single-line path's. Flipped by #1246 ruling 3
    // (the true row, 1:1 before): the text is compared untrimmed, and "\n        true\n    " is not the policy's true.
    [Theory]
    [InlineData("RunAnalyzers", "false", "Directory.Build.props:3:5")]
    [InlineData("TreatWarningsAsErrors", "true", "Directory.Build.props:3:5")]
    public void SplitOpenTagWithTheTextOnLaterLines_ReadsTheUntrimmedText(string name, string value, string where)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <" + name,
            "      >",
            "        " + value,
            "    </" + name + ">"));

        Finding finding = Assert.Single(Scan((name, "false")).Findings);

        Assert.Equal(where, FindingFormat.Where(finding));
    }

    // The text of a split open tag ends at its own close tag, not at a later element of the same name. Changed by #1246
    // ruling 3: the close tag moved onto the text's line, since a text padded by the line break ("true\n    ") is no longer
    // the safe true and would be a location of its own.
    [Fact]
    public void SplitOpenTagFollowedByTheSameElement_ReadsOnlyItsOwnText()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <TreatWarningsAsErrors",
            "      >true</TreatWarningsAsErrors>",
            Element("TreatWarningsAsErrors", "true")));

        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    // A split open tag that never ends before the end of the file has no text: an empty TreatWarningsAsErrors is a
    // finding at the element's line next to the not-well-formed finding, and the read does not run past the last line.
    [Fact]
    public void SplitOpenTagNeverEndingBeforeTheEndOfTheFile_IsAFindingAtTheElement()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            ["<Project>", "  <PropertyGroup>", "    <TreatWarningsAsErrors", "      Condition=\"'$(X)' == '1'\""]);

        CheckReport report = Scan(("TreatWarningsAsErrors", "false"));

        Assert.Equal(2, report.Findings.Count);
        Finding finding = Assert.Single(report.Findings,
            f => f.Message.StartsWith("TreatWarningsAsErrors", StringComparison.Ordinal));
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        _ = Assert.Single(report.Findings, f => f.Message.StartsWith("not well-formed", StringComparison.Ordinal));
    }

    // XML has no backslash escape: the quote after the backslash closes the attribute value and the '>' after it ends
    // the open tag. Fails on 4b1e46c3 for RunAnalyzers: the value ran on to the end of the line, the text was empty
    // (allowed) and the finding fell back to the project file.
    [Theory]
    [InlineData("RunAnalyzers", """    <RunAnalyzers Label="\">false</RunAnalyzers>""")]
    [InlineData("RunAnalyzers", """    <RunAnalyzers Label='\'>false</RunAnalyzers>""")]
    [InlineData("TreatWarningsAsErrors", """    <TreatWarningsAsErrors Label="\">false</TreatWarningsAsErrors>""")]
    public void AttributeValueEndingInABackslash_ForbiddenValue_IsAFindingAtTheElement(string name, string line)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(line));

        Finding finding = Assert.Single(Scan((name, "false")).Findings);

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        Assert.DoesNotContain(Outside, finding.Message, StringComparison.Ordinal);
    }

    // Fails on 4b1e46c3: the text was read as empty, not the policy's 'true', so the allowed line was a false finding.
    [Fact]
    public void AttributeValueEndingInABackslash_AllowedValue_IsNotALocation()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            """    <TreatWarningsAsErrors Label="\">true</TreatWarningsAsErrors>"""));

        Finding finding = Assert.Single(Scan(("TreatWarningsAsErrors", "false")).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    // The close tag of an earlier element on the line of a split open tag does not end the new element: its text is
    // read up to its own close tag. Fails on 4b1e46c3: the earlier close tag was taken as the new element's, the text
    // was empty (allowed) and the finding fell back to the project file.
    [Fact]
    public void SplitOpenTagAfterTheCloseTagOfAnEarlierElement_IsAFindingAtTheSecondElement()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <RunAnalyzers>true",
            "    </RunAnalyzers><RunAnalyzers",
            "      >false</RunAnalyzers>"));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "false")).Findings);

        Assert.Equal("Directory.Build.props:4:20", FindingFormat.Where(finding));
        Assert.DoesNotContain(Outside, finding.Message, StringComparison.Ordinal);
    }

    // Open tags that never end, one per line up to the end of the file: each one's look-ahead stops at the next, each
    // has no text (a finding at its own line for TreatWarningsAsErrors) and the file is not well-formed.
    [Fact]
    public void UnterminatedOpenTagsOnSeveralLines_AreEachAFindingAtTheirLine()
    {
        _ = _repo.WriteSource("Directory.Build.props",
            ["<Project>", "  <PropertyGroup>", "    <TreatWarningsAsErrors", "    <TreatWarningsAsErrors",
                "    <TreatWarningsAsErrors",
            ]);

        CheckReport report = Scan(("TreatWarningsAsErrors", "false"));

        Assert.Equal(4, report.Findings.Count);
        string[] where =
        [
            .. report.Findings
                .Where(f => f.Message.StartsWith("TreatWarningsAsErrors", StringComparison.Ordinal))
                .Select(f => FindingFormat.Where(f))
                .Order(StringComparer.Ordinal),
        ];
        string[] expected = ["Directory.Build.props:3:5", "Directory.Build.props:4:5", "Directory.Build.props:5:5"];
        Assert.Equal(expected, where);
        Finding notWellFormed = Assert.Single(report.Findings,
            f => f.Message.StartsWith("not well-formed", StringComparison.Ordinal));
        Assert.Equal("Directory.Build.props:1:1", FindingFormat.Where(notWellFormed));
    }

    // An open of the same element after the '>' that ended the split open tag is not a re-open: the look-ahead keeps
    // the lines up to the first element's close tag and its text is read whole.
    [Theory]
    [InlineData("    <RunAnalyzers\n      >false</RunAnalyzers><RunAnalyzers>true</RunAnalyzers>")]
    [InlineData("    <RunAnalyzers\n      Condition=\"'$(X)' == '1'\"\n      >\n      false\n    </RunAnalyzers>\n"
        + "    <RunAnalyzers>true</RunAnalyzers>")]
    public void SplitOpenTagThenTheSameElementAfterItsTagEnd_ReadsTheWholeText(string lines)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(lines.Split('\n')));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "false")).Findings);

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    // A longer name that starts with the element's name, on an attribute line of the split open tag, is not a re-open
    // of the element: the look-ahead goes on to the tag's '>' and the text after it. The '<' in the value makes the
    // file not well-formed; the line scan still reads it.
    [Fact]
    public void LongerNameOnAnAttributeLineOfASplitOpenTag_IsNotAReOpen()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <RunAnalyzers",
            "      Label=\"<RunAnalyzersDuringBuild\"",
            "      >false</RunAnalyzers>"));

        CheckReport report = Scan(("RunAnalyzers", "false"));

        Assert.Equal(2, report.Findings.Count);
        Finding finding = Assert.Single(report.Findings, f => f.Message is "RunAnalyzers is 'false'");
        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
        _ = Assert.Single(report.Findings, f => f.Message.StartsWith("not well-formed", StringComparison.Ordinal));
    }

    [Fact]
    public void ElementNames_AreCaseInsensitive()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <runanalyzers>false</runanalyzers>"));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "false")).Findings);

        Assert.Equal("Directory.Build.props:3:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void SelfClosingElement_DoesNotMakeLaterLinesCount()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <RunAnalyzers />",
            "    <Description>false</Description>"));

        Finding finding = Assert.Single(Scan(("RunAnalyzers", "false")).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void SameElementInSeveralBuildFiles_IsAFindingPerLine()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("RunAnalyzers", "false")));
        _ = _repo.WriteSource("src/App/App.csproj", PropsWith(Element("RunAnalyzers", "false")));

        CheckReport report = Scan(("RunAnalyzers", "false"));

        Assert.Equal(
            ["Directory.Build.props", "src/App/App.csproj"],
            [.. report.Findings.Select(f => f.Path).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void SameFindingInTwoTargetFrameworks_IsOneFindingListingBoth()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(Element("RunAnalyzers", "false")));
        string[] tfms = ["net9.0", "net10.0"];
        foreach (string tfm in tfms)
        {
            _ = _repo.AddScanned("App", tfm, p => p with
            {
                Properties = HealthyWith(("RunAnalyzers", "false")),
                ConfigFiles = [PackageConfigOutside],
            });
        }

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(["net10.0", "net9.0"], finding.TargetFrameworks);
    }

    [Fact]
    public void ProjectWithoutTheProperty_ReportsNothingForIt()
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [PackageConfigOutside] });

        Assert.Empty(_repo.Build().Findings);
    }
}
