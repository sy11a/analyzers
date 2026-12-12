using System.Text;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The lint side of the test tiers (case 0002): SY-TIERLIST for a tier whose banned-symbol lists did not reach the
/// compiler, trust of the package's TestGate analyzer, and the bypass findings for the SYT rules.
/// </summary>
public sealed class TestTierLintTests : IDisposable
{
    private const string CoverletMtpVersion = "10.1.0";
    private const string TestGateDll = "Sy11a.Analyzers.TestGate.dll";
    private const string SmallList = TestRepo.TierSmallListName;
    private const string MediumList = TestRepo.TierMediumListName;
    private const string TestProjectsList = TestRepo.TestProjectsListName;
    private const string ProductionList = TestRepo.ProductionListName;

    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf(("SYT0001", "error"), ("SYT0002", "error")),
    };

    private InjectLayout? _profile;

    public void Dispose()
    {
        _repo.Dispose();
        _profile?.Dispose();
    }

    // #1221: a profile run whose verified sy11a.analyzers copy (below the run's policy root, at the audited version) carries
    // the package's real buildTransitive files; the inject policy snapshots them as they are now. `extraNames` are copies
    // of the production list under other names, laid next to it before the snapshot (so the snapshot verifies them too).
    // Returns the copy's buildTransitive folder, the package dir a profile build records.
    private string UseProfileInjectCopy(params string[] extraNames)
    {
        _profile ??= new InjectLayout("sy11a-tierlist-inject-");
        string packageDirectory = Path.Combine(_profile.PolicyRoot, InjectLayout.Sy11aId, AuditedSdk.PackageVersion);
        string buildTransitive = Path.Combine(packageDirectory, "buildTransitive");
        TestRepo.InstallPackageFiles(buildTransitive);
        foreach (string name in extraNames)
        {
            File.Copy(Path.Combine(buildTransitive, ProductionList), Path.Combine(buildTransitive, name));
        }

        ResolvedPackage copy = new(new PolicyPackage(InjectLayout.Sy11aId, AuditedSdk.PackageVersion), packageDirectory, Directory.GetFiles(buildTransitive), []);
        _repo.Inject = _profile.Policy("inject.globalconfig", "hash", [copy]);
        return buildTransitive;
    }

    // A project of the profile run: the recorded package dir is the inject copy's buildTransitive folder, and the main
    // globalconfig the compiler read is the copy's (so the package counts as applied), not the cache folder's.
    private void AddProfileProject(string? tier, string buildTransitive, string[] additionalFiles, string testFlag = "IsTestProject",
        string? testSupport = null, string? evalTestSupport = null, string? evalTier = null, string name = "App")
    {
        _ = AddTiered(tier, additionalFiles, testFlag: testFlag, name: name, packageDir: buildTransitive, evalTier: evalTier, testSupport: testSupport, evalTestSupport: evalTestSupport);
        _repo.ReconfigureLast(p => p with
        {
            ConfigFiles = [.. p.ConfigFiles.Where(f => !string.Equals(f, _repo.MainConfigPath, StringComparison.Ordinal)), Path.Combine(buildTransitive, "Sy11a.Analyzers.globalconfig")],
        });
    }

    private void RecordProductionListCompileTimeHash(string hash) => RecordCompileTimeHash(ProductionList, hash);

    private void RecordCompileTimeHash(string list, string hash) =>
        _repo.ReconfigureLast(p => p with { InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal) { [PackageFile(list)] = hash } });

    private string PackageFile(string name) => Path.Combine(_repo.PackageDir, name);

    // The ten shape facts SYT0003-SYT0006 and SYT0009 read; their recorded values stay empty in these fixtures, like the
    // values of a project that is not a test project, and the generated editorconfig carries them empty too.
    private static readonly string[] _shapeProperties =
    [
        "Sy11aShapeComputed",
        "Sy11aShapeHasXunit3",
        "Sy11aShapeXunit3Inline",
        "Sy11aShapeXunit3Version",
        "Sy11aShapeTargetFrameworks",
        "Sy11aShapeReferenceTargetFrameworks",
        "Sy11aShapeMtpProperties",
        "Sy11aShapeHasCoverletMtp",
        "Sy11aShapeCoverletMtpInline",
        "Sy11aShapeCoverletMtpVersion",
    ];

    private static readonly string[] _allVisibleProperties = ["Sy11aTestTier", "IsTestProject", "IsTestingPlatformApplication", .. _shapeProperties];

    // The lines of GeneratedLines: is_global, the three tier inputs and the ten shape facts. A line a test appends
    // is line GeneratedLineCount + 1.
    private const int GeneratedLineCount = 14;

    private const string StampName = "Sy11a.TestTier.g.cs";

    private string IntermediateDir(string name = "App") => _repo.FullPath($"src/{name}/obj/Debug/net10.0");

    private static string StampLine(string tier) => $"[assembly: System.Reflection.AssemblyMetadata(\"Sy11aTestTier\", \"{tier}\")]";

    // The stamp the package writes for a valid tier into the project's intermediate directory; no compile files otherwise.
    private string[] CorrectCompileFiles(string? tier, string name)
    {
        string trimmed = tier?.Trim() ?? string.Empty;
        return trimmed is "small" or "medium" or "large"
            ? [_repo.WriteSource($"src/{name}/obj/Debug/net10.0/{StampName}", StampLine(trimmed))]
            : [];
    }

    // A project that records the given tier and test flag, the given lists as its AdditionalFiles, the three
    // CompilerVisibleProperty entries, one intermediate directory and (for a valid tier) the correct stamp as a compile
    // file. The optional arguments replace what a healthy build records.
    //
    // The project also gets the SDK-generated editorconfig a healthy build writes: its content equals the recorded
    // tier inputs, its path is recorded as GeneratedMSBuildEditorConfigFile and listed among the config files. The
    // generated* arguments break one of those three.
    private CompiledProject AddTiered(
        string? tier,
        string[] additionalFiles,
        string testFlag = "IsTestProject",
        string name = "App",
        string? packageDir = null,
        string[]? visibleProperties = null,
        string[]? compileFiles = null,
        string[]? configFiles = null,
        string[]? generatedLines = null,
        bool writeGenerated = true,
        bool recordGenerated = true,
        bool listGenerated = true,
        string? generatorSwitch = null,
        string? evalIsTestProject = null,
        string? evalIsTestingPlatformApplication = null,
        string? evalTier = null,
        string? testSupport = null,
        string? evalTestSupport = null)
    {
        string[] stampFiles = compileFiles ?? CorrectCompileFiles(tier, name);
        string generated = GeneratedPath(name);
        List<string> extraConfigFiles = [];
        if (listGenerated)
        {
            extraConfigFiles.Add(generated);
        }

        if (configFiles is not null)
        {
            extraConfigFiles.AddRange(configFiles);
        }

        return _repo.AddScanned(name, "net10.0", p =>
        {
            Dictionary<string, string> properties = new(p.Properties, StringComparer.OrdinalIgnoreCase);
            RecordDeclaredInputs(properties, tier, testFlag, testSupport, packageDir);

            if (writeGenerated)
            {
                string Recorded(string property) => properties.TryGetValue(property, out string? value) ? value : string.Empty;
                _ = _repo.WriteSource(
                    $"src/{name}/obj/Debug/net10.0/{name}.GeneratedMSBuildEditorConfig.editorconfig",
                    generatedLines ?? GeneratedLines(Recorded("Sy11aTestTier"), Recorded("IsTestProject"), Recorded("IsTestingPlatformApplication")));
            }

            if (generatorSwitch is not null)
            {
                properties["GenerateMSBuildEditorConfigFile"] = generatorSwitch;
            }

            properties["GeneratedMSBuildEditorConfigFile"] = recordGenerated ? generated : string.Empty;

            RecordEvaluatedInputs(properties, evalIsTestProject, evalIsTestingPlatformApplication, evalTier, evalTestSupport);

            return p with
            {
                ProjectPath = _repo.FullPath($"src/{name}/{name}.csproj"),
                Properties = properties,
                AdditionalFiles = additionalFiles,
                CompilerVisibleProperties = visibleProperties ?? _allVisibleProperties,
                CompileFiles = stampFiles,
                IntermediateDirectories = [IntermediateDir(name)],
                ConfigFiles = [.. p.ConfigFiles, .. extraConfigFiles],
            };
        });
    }

    private static void RecordDeclaredInputs(Dictionary<string, string> properties, string? tier, string testFlag, string? testSupport, string? packageDir)
    {
        if (tier is not null)
        {
            properties["Sy11aTestTier"] = tier;
        }

        if (testFlag.Length > 0)
        {
            properties[testFlag] = "true";
        }

        if (testSupport is not null)
        {
            properties["Sy11aTestSupport"] = testSupport;
        }

        if (packageDir is null)
        {
            return;
        }

        properties["Sy11aAnalyzersPackageDir"] = packageDir;
    }

    // The evaluation-time tier inputs the targets record next to the run-time ones; a healthy build has them equal.
    private static void RecordEvaluatedInputs(Dictionary<string, string> properties, string? isTestProject, string? isTestingPlatformApplication, string? tier, string? testSupport = null)
    {
        string Recorded(string property) => properties.TryGetValue(property, out string? value) ? value : string.Empty;
        properties["Sy11aEvalIsTestProject"] = isTestProject ?? Recorded("IsTestProject");
        properties["Sy11aEvalIsTestingPlatformApplication"] = isTestingPlatformApplication ?? Recorded("IsTestingPlatformApplication");
        properties["Sy11aEvalTestTier"] = tier ?? Recorded("Sy11aTestTier");
        properties["Sy11aEvalTestSupport"] = testSupport ?? Recorded("Sy11aTestSupport");
    }

    private string GeneratedPath(string name = "App") =>
        Path.Combine(IntermediateDir(name), $"{name}.GeneratedMSBuildEditorConfig.editorconfig");

    private static string[] GeneratedLines(string tier, string isTestProject, string isTestingPlatformApplication)
    {
        return
        [
            "is_global = true",
            $"build_property.Sy11aTestTier = {tier}",
            $"build_property.IsTestProject = {isTestProject}",
            $"build_property.IsTestingPlatformApplication = {isTestingPlatformApplication}",
            .. _shapeProperties.Select(name => $"build_property.{name} = "),
        ];
    }

    private static string GeneratedMismatch(string generated, string keys, string project = "App") =>
        $"the generated editorconfig {generated} disagrees with the recorded tier inputs for {project}: {keys}";

    private string[] AllLists() => [PackageFile(TestProjectsList), PackageFile(MediumList), PackageFile(SmallList)];

    private string[] TierListMessages() =>
        [.. _repo.Build().Findings.Where(f => f.RuleId is "SY-TIERLIST").Select(f => f.Message).Order(StringComparer.Ordinal)];

    private string[] TierRoleMessages() =>
        [.. _repo.Build().Findings.Where(f => f.RuleId is "SY-TIERROLE").Select(f => f.Message).Order(StringComparer.Ordinal)];

    // An SDK-style project file whose first property group holds TargetFramework (line 4) and then the given lines
    // (line 5 on).
    private static string[] ProjectFileWith(params string[] properties)
    {
        return
        [
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            string.Empty,
            "  <PropertyGroup>",
            "    <TargetFramework>net10.0</TargetFramework>",
            .. properties,
            "  </PropertyGroup>",
            string.Empty,
            "</Project>",
        ];
    }

    private Finding TierRoleFinding() => Assert.Single(_repo.Build().Findings, f => f.RuleId is "SY-TIERROLE");

    // Every SY-TIERROLE anchor (path, line, column), ordered by path and then line.
    private (string Path, int Line, int Column)[] TierRoleAnchors()
    {
        return
        [
            .. _repo.Build().Findings
                .Where(f => f.RuleId is "SY-TIERROLE")
                .Select(f => (f.Path, f.StartLine, f.StartColumn))
                .OrderBy(a => a.Path, StringComparer.Ordinal)
                .ThenBy(a => a.StartLine),
        ];
    }

    private static string DeclaresTier(string project, string tier) =>
        $"{project} declares Sy11aTestTier '{tier}' but is neither a test project (IsTestProject, IsTestingPlatformApplication) nor declared test support (Sy11aTestSupport)";

    private static string TierMissing(string tier, string list, string project = "App") =>
        $"the {tier} test tier requires {list}; it is missing, moved or altered for {project}";

    private static string TestProjectsMissing(string project = "App") =>
        $"the test-project rules require {TestProjectsList}; it is missing, moved or altered for {project}";

    private static string ProductionMissing(string project = "App") =>
        $"the production-project rules require {ProductionList}; it is missing, moved or altered for {project}";

    private static string InvalidTier(string tier, string role = "a test project", string project = "App") =>
        $"{project} is {role} without a valid Sy11aTestTier: '{tier}' is not one of small, medium or large";

    private static string StampMissing(string tier, string project = "App") =>
        $"the {tier} test tier requires the stamp {StampName} among the compile items; it is missing, moved or altered for {project}";

    private static string VisibleMissing(string names, string project = "App") =>
        $"the analyzers' tier inputs require the CompilerVisibleProperty entries {names}; they are missing for {project}";

    // ---- SY-TIERLIST ----

    [Fact]
    public void SmallProject_WithAllLists_IsClean()
    {
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), PackageFile(SmallList)]);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void SmallProject_LackingTierSmall_IsOneFindingAtTheProjectFile()
    {
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList)]);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-TIERLIST", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(TierMissing("small", SmallList), finding.Message);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void SmallProject_LackingBothTierLists_IsTwoFindings()
    {
        _ = AddTiered("small", [PackageFile(TestProjectsList)]);

        string[] messages = TierListMessages();

        Assert.Equal([TierMissing("small", MediumList), TierMissing("small", SmallList)], messages);
    }

    [Fact]
    public void MediumProject_LackingTierMedium_IsOneFinding()
    {
        _ = AddTiered("medium", [PackageFile(TestProjectsList)]);

        Assert.Equal([TierMissing("medium", MediumList)], TierListMessages());
    }

    [Fact]
    public void MediumProject_WithoutTierSmall_IsClean()
    {
        _ = AddTiered("medium", [PackageFile(TestProjectsList), PackageFile(MediumList)]);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void ListAtAPathOutsideTheTrustedPackageFolder_IsAFindingEvenWithTheRightContent()
    {
        string elsewhere = _repo.OutsidePath("lists");
        _ = Directory.CreateDirectory(elsewhere);
        File.Copy(PackageFile(SmallList), Path.Combine(elsewhere, SmallList));
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), Path.Combine(elsewhere, SmallList)]);

        Assert.Equal([TierMissing("small", SmallList)], TierListMessages());
    }

    [Fact]
    public void ListInsideTheRepository_IsAFindingEvenWithTheRightContent()
    {
        string copy = _repo.FullPath("tools/" + SmallList);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(PackageFile(SmallList), copy);
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), copy]);

        Assert.Equal([TierMissing("small", SmallList)], TierListMessages());
    }

    [Theory]
    [InlineData(SmallList)]
    [InlineData(MediumList)]
    public void ListWithAlteredContentAtTheTrustedPath_IsAFinding(string altered)
    {
        File.AppendAllText(PackageFile(altered), Environment.NewLine + "T:System.String;weakened" + Environment.NewLine);
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), PackageFile(SmallList)]);

        Assert.Equal([TierMissing("small", altered)], TierListMessages());
    }

    [Fact]
    public void ListWithTheRightNameInAnotherFolderNextToTheTrustedOne_DoesNotCountForTheMissingOne()
    {
        // Only the list at the recorded package folder counts: the same file name one folder deeper is not it.
        string deeper = Path.Combine(_repo.PackageDir, "sub");
        _ = Directory.CreateDirectory(deeper);
        File.Copy(PackageFile(SmallList), Path.Combine(deeper, SmallList));
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), Path.Combine(deeper, SmallList)]);

        Assert.Equal([TierMissing("small", SmallList)], TierListMessages());
    }

    [Theory]
    [InlineData("IsTestProject")]
    [InlineData("IsTestingPlatformApplication")]
    public void LargeTestProject_WithTheTestProjectsList_IsCleanAndNeedsNoTierList(string testFlag)
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)], testFlag);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void LargeTestSupport_WithTheTestProjectsList_IsClean()
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)], testFlag: string.Empty);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void TierWithSurroundingWhitespace_IsReadTrimmedAndStillNeedsItsLists()
    {
        _ = AddTiered("  small ", [PackageFile(TestProjectsList), PackageFile(MediumList)]);

        Assert.Equal([TierMissing("small", SmallList)], TierListMessages());
    }

    [Theory]
    [InlineData("huge", "IsTestProject")]
    [InlineData("Small", "IsTestProject")]
    [InlineData("", "IsTestProject")]
    [InlineData("   ", "IsTestProject")]
    [InlineData(null, "IsTestProject")]
    [InlineData("huge", "IsTestingPlatformApplication")]
    [InlineData(null, "IsTestingPlatformApplication")]
    public void TestProject_WithAnEmptyOrInvalidTier_IsAFinding(string? tier, string testFlag)
    {
        _ = AddTiered(tier, [PackageFile(TestProjectsList)], testFlag);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-TIERLIST", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(InvalidTier(tier?.Trim() ?? string.Empty), finding.Message);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData("huge")]
    [InlineData("Large")]
    public void TestSupport_WithAnInvalidTier_IsAFinding(string tier)
    {
        _ = AddTiered(tier, [PackageFile(TestProjectsList)], testFlag: string.Empty);

        Assert.Equal([InvalidTier(tier, role: "test support")], TierListMessages());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ProjectWithoutAValidTierThatIsNotATestProject_GetsNoTierListFinding(string? tier)
    {
        _ = AddTiered(tier, [PackageFile(ProductionList)], testFlag: string.Empty);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void ProductionProject_WithTheTrustedProductionList_IsClean()
    {
        _ = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);

        Assert.Empty(TierListMessages());
    }

    [Fact]
    public void ProductionProject_WithoutTheProductionList_IsOneFinding()
    {
        _ = AddTiered(tier: null, [], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    [Fact]
    public void ProductionProject_WithAProductionListCopyOutsideThePackageFolder_IsAFinding()
    {
        string elsewhere = Path.Combine(_repo.Outside, "elsewhere");
        _ = Directory.CreateDirectory(elsewhere);
        File.Copy(PackageFile(ProductionList), Path.Combine(elsewhere, ProductionList));
        _ = AddTiered(tier: null, [Path.Combine(elsewhere, ProductionList)], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    [Fact]
    public void ProductionProject_WithAnAlteredProductionListAtTheTrustedPath_IsAFinding()
    {
        File.AppendAllText(PackageFile(ProductionList), Environment.NewLine);
        _ = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    [Fact]
    public void ProductionProject_WhoseListIsOnlyUnreadableAtTheRecordedPathButCarriesTheCompileTimeHash_IsClean()
    {
        _ = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);
        RecordProductionListCompileTimeHash(AuditedSdk.ProductionListHash);
        File.Delete(PackageFile(ProductionList));

        Assert.Empty(TierListMessages());
    }

    [Fact]
    public void ProductionProject_WhoseCompileTimeHashDiffersEvenThoughTheDiskBytesAreRight_IsAFinding()
    {
        _ = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);
        RecordProductionListCompileTimeHash(new string('0', 64));

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    [Fact]
    public void ProductionProject_WithTheLiveLoggerAndNoCompileTimeHashForTheList_IsAFinding()
    {
        _ = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);
        _repo.RequireCompileTimeHashes = true;

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    [Fact]
    public void ProductionProject_WithTheLiveLoggerAndAnUnstableRecordedHash_IsAFinding()
    {
        _ = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);
        RecordCompileTimeHash(ProductionList, "unstable");
        _repo.RequireCompileTimeHashes = true;

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    [Fact]
    public void SmallTierProject_WhoseTierListCompileTimeHashDiffersEvenThoughTheDiskBytesAreRight_IsAFinding()
    {
        _ = AddTiered("small", AllLists());
        RecordCompileTimeHash(SmallList, new string('0', 64));

        Assert.Equal([TierMissing("small", SmallList)], TierListMessages());
    }

    // #1221: profile mode no longer skips the production list; an inject with no package copy leaves the cache folder as the
    // trusted place, and a project there without the list is a finding as outside profile mode.
    [Fact]
    public void ProductionProject_UnderAnInjectWithoutAPackageCopy_WithoutTheList_IsOneFinding()
    {
        _ = AddTiered(tier: null, [], testFlag: string.Empty);
        _repo.Inject = new InjectPolicy([], string.Empty, string.Empty, _repo.Outside, [],
            new Dictionary<string, string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    // #1221: the profile run adds the production list from the verified inject copy; that copy is the trusted list.
    [Fact]
    public void ProductionProject_InProfileModeWithTheListFromTheInjectCopy_IsClean()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject(tier: null, copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Empty(TierListMessages());
    }

    [Fact]
    public void ProductionProject_InProfileModeWithoutTheList_IsOneFinding()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject(tier: null, copy, [], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    // The cache folder's list is not the copy the profile run verified and imported.
    [Fact]
    public void ProductionProject_InProfileModeWithTheListFromTheCacheFolder_IsOneFinding()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject(tier: null, copy, [PackageFile(ProductionList)], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    // The bytes changed after the inject verified them: the recorded hash no longer matches.
    [Fact]
    public void ProductionProject_InProfileModeWithAnInjectCopyAlteredAfterTheVerify_IsOneFinding()
    {
        string copy = UseProfileInjectCopy();
        File.AppendAllText(Path.Combine(copy, ProductionList), Environment.NewLine);
        AddProfileProject(tier: null, copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    // #1221: the project name comes from the build, so it reaches every SY-TIERLIST message neutralised.
    private const string OddProject = "A\npp`";
    private const string OddProjectEscaped = "A\\u000App\\u0060";

    [Fact]
    public void TestProjectWithoutTheListsAndNamedWithALineBreakAndABacktick_NamesItEscaped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break is not valid in a Windows file name");
        _ = AddTiered("small", [], name: OddProject);

        Assert.Equal(
            [.. new[] { TierMissing("small", MediumList, OddProjectEscaped), TierMissing("small", SmallList, OddProjectEscaped), TestProjectsMissing(OddProjectEscaped) }.Order(StringComparer.Ordinal)],
            TierListMessages());
    }

    [Fact]
    public void ProductionProjectWithoutTheListAndNamedWithALineBreakAndABacktick_NamesItEscaped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break is not valid in a Windows file name");
        _ = AddTiered(tier: null, [], testFlag: string.Empty, name: OddProject);

        Assert.Equal([ProductionMissing(OddProjectEscaped)], TierListMessages());
    }

    [Fact]
    public void TestProjectWithoutTheStampAndNamedWithALineBreakAndABacktick_NamesItEscaped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break is not valid in a Windows file name");
        _ = AddTiered("small", AllLists(), name: OddProject, compileFiles: []);

        Assert.Equal([StampMissing("small", OddProjectEscaped)], TierListMessages());
    }

    // #1221 (isolates the inject branch of IsTrustedTierListPath): the project records the cache folder as its package
    // dir and the list lies there, so the exact <packageDir>/<name> match and the audited hash hold; without the inject
    // the list is trusted, and only the inject branch (the list must be the verified inject copy) refuses it while the
    // inject holds packages. Called directly: a project whose package dir is not the inject copy is never "applied", so
    // the repository check would skip it before it asked about the list.
    [Fact]
    public void TierListPath_InProfileModeWithTheCacheFolderAsThePackageDir_IsNotTrusted()
    {
        _ = UseProfileInjectCopy();
        CompiledProject project = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);
        string list = PackageFile(ProductionList);

        Assert.True(PackageLocation.IsTrustedTierListPath(_repo.Trust, _repo.Root, selfPolicy: false, project, list, AuditedSdk.ProductionListHash));
        Assert.False(PackageLocation.IsTrustedTierListPath(_repo.Trust, _repo.Root, selfPolicy: false, project, list, AuditedSdk.ProductionListHash, inject: _repo.Inject));
    }

    // #1221 (isolates the dotnet-mode compile-time check): the inject recorded (and the disk holds) an altered copy, and the
    // compiler read the audited bytes. The audited-hash compare alone would accept the compile-time hash; only the compare
    // with the inject's recorded hash refuses it.
    [Fact]
    public void ProductionProject_InProfileModeWhoseCompileTimeHashDiffersFromTheInjectsRecordedHash_IsOneFinding()
    {
        string copy = UseProfileInjectCopy();
        string list = Path.Combine(copy, ProductionList);
        File.AppendAllText(list, Environment.NewLine);
        ResolvedPackage altered = new(new PolicyPackage(InjectLayout.Sy11aId, AuditedSdk.PackageVersion), Path.GetDirectoryName(copy)!, Directory.GetFiles(copy), []);
        _repo.Inject = _profile!.Policy("inject.globalconfig", "hash", [altered]) with { RequireCompileTimeHashes = true };
        _repo.RequireCompileTimeHashes = true;
        AddProfileProject(tier: null, copy, [list], testFlag: string.Empty);
        string config = Path.Combine(copy, "Sy11a.Analyzers.globalconfig");
        _repo.ReconfigureLast(p => p with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [config] = FileSha256.ComputeOrNull(config)!,
                [list] = AuditedSdk.ProductionListHash,
            },
        });

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    // A list under another casing of the name is not the list the package adds; the spelling is refused (fail closed).
    [Fact]
    public void ProductionProject_InProfileModeWithTheListUnderAWrongCaseName_IsOneFinding()
    {
        const string wrongCase = "bannedsymbols.production.txt";
        string copy = UseProfileInjectCopy(wrongCase);
        AddProfileProject(tier: null, copy, [Path.Combine(copy, wrongCase)], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    // #1221: outside profile mode too, a hash-equal list under a wrong-case name in the trusted folder is not the trusted list.
    [Fact]
    public void ProductionProject_WithTheListUnderAWrongCaseNameInThePackageFolder_IsOneFinding()
    {
        const string wrongCase = "BannedSymbols.production.txt";
        File.Copy(PackageFile(ProductionList), PackageFile(wrongCase));
        _ = AddTiered(tier: null, [PackageFile(wrongCase)], testFlag: string.Empty);

        Assert.Equal([ProductionMissing()], TierListMessages());
    }

    // #1221: a profile-mode test project takes the same path for the TestProjects and tier lists: the inject copy's lists are
    // trusted, the cache folder's are not.
    [Fact]
    public void SmallTierProject_InProfileModeWithTheListsFromTheInjectCopy_IsClean()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, TestProjectsList), Path.Combine(copy, MediumList), Path.Combine(copy, SmallList)]);

        Assert.Empty(TierListMessages());
    }

    [Fact]
    public void SmallTierProject_InProfileModeWithTheListsFromTheCacheFolder_IsAFindingPerList()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, AllLists());

        Assert.Equal(
            [.. new[] { TestProjectsMissing(), TierMissing("small", MediumList), TierMissing("small", SmallList) }.Order(StringComparer.Ordinal)],
            TierListMessages());
    }

    [Fact]
    public void TestProject_WithoutTheProductionList_NeedsNoProductionList()
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)]);

        Assert.Empty(TierListMessages());
    }

    [Fact]
    public void TestProjectWithoutATier_AndWithAnAlteredTestProjectsList_IsTwoFindings()
    {
        File.AppendAllText(PackageFile(TestProjectsList), Environment.NewLine + "T:System.String;weakened" + Environment.NewLine);
        _ = AddTiered(tier: null, [PackageFile(TestProjectsList)]);

        Assert.Equal([InvalidTier(string.Empty), TestProjectsMissing()], TierListMessages());
    }

    [Fact]
    public void TestProjectWithoutATier_AndWithoutTheTestProjectsList_IsTwoFindings()
    {
        _ = AddTiered(tier: null, []);

        Assert.Equal([InvalidTier(string.Empty), TestProjectsMissing()], TierListMessages());
    }

    // ---- SY-TIERROLE ----

    [Fact]
    public void ProfileProductionProject_DeclaringATier_IsReported()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Contains(DeclaresTier("App", "small"), TierRoleMessages(), StringComparer.Ordinal);
    }

    [Fact]
    public void ProfileProductionProject_DeclaringATierEvaluatedViewOnly_IsReported()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject(tier: null, copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, evalTier: "small");

        Assert.Contains(DeclaresTier("App", "small"), TierRoleMessages(), StringComparer.Ordinal);
    }

    [Fact]
    public void ProfileTestSupport_WithSy11aTestSupport_IsNotReported()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, testSupport: "true");

        Assert.Empty(TierRoleMessages());
    }

    [Fact]
    public void ProfileTestSupport_WithEvaluatedViewSupportOnly_IsNotReported()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, evalTestSupport: "true");

        Assert.Empty(TierRoleMessages());
    }

    [Fact]
    public void ProfileTestProject_DeclaringATier_IsNotReported()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, TestProjectsList), Path.Combine(copy, MediumList), Path.Combine(copy, SmallList)]);

        Assert.Empty(TierRoleMessages());
    }

    [Fact]
    public void CorpusProductionProject_DeclaringATier_GetsNoTierRole()
    {
        _ = AddTiered("small", AllLists(), testFlag: string.Empty);

        Assert.Empty(TierRoleMessages());
    }

    [Fact]
    public void ProfileProductionProject_WithWhitespaceTier_IsNotReported()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("   ", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, evalTier: "   ");

        Assert.Empty(TierRoleMessages());
    }

    // The " true " row moved to ProfileTestSupport_Padded_IsNotDeclaredSupport by #1246 ruling 3: the flag picks the
    // lenient role, so it is matched untrimmed, as MSBuild's `'$(Sy11aTestSupport)' == 'true'` matches it.
    [Theory]
    [InlineData("TRUE")]
    public void ProfileTestSupport_CaseInsensitive(string value)
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, testSupport: value);

        Assert.Empty(TierRoleMessages());
    }

    // U7 (#1246 ruling 3): a padded true declares no test support, so the tier on a production project is reported.
    [Theory]
    [InlineData(" true ")]
    [InlineData("\n  true\n")]
    public void ProfileTestSupport_Padded_IsNotDeclaredSupport(string value)
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, testSupport: value);

        Assert.Equal([DeclaresTier("App", "small")], TierRoleMessages());
    }

    // U6 (#1246 ruling 3): a padded IsTestProject, at evaluation and at run time, is no test project to MSBuild's
    // `'$(IsTestProject)' == 'true'`, so the tier it declares is reported.
    [Fact]
    public void ProfileProject_WithAPaddedTestFlag_IsAProductionProjectDeclaringATier()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);
        _repo.ReconfigureLast(p => p with
        {
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["IsTestProject"] = " true ",
                ["Sy11aEvalIsTestProject"] = " true ",
            },
        });

        Assert.Equal([DeclaresTier("App", "small")], TierRoleMessages());
    }

    [Fact]
    public void ProfileProductionProject_OddNameIsNeutralised()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break is not valid in a Windows file name");
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, name: OddProject);

        Assert.Contains(DeclaresTier(OddProjectEscaped, "small"), TierRoleMessages(), StringComparer.Ordinal);
    }

    [Fact]
    public void SupportWithoutTier_IsNotReported()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject(tier: null, copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty, testSupport: "true");

        Assert.Empty(TierRoleMessages());
    }

    [Fact]
    public void ProfileProductionProject_WithAnInvalidTier_IsOnlyATierRoleFinding()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("bogus", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Contains(DeclaresTier("App", "bogus"), TierRoleMessages(), StringComparer.Ordinal);
        Assert.DoesNotContain(InvalidTier("bogus", role: "test support"), TierListMessages(), StringComparer.Ordinal);
    }

    // A profile project the package does not reach (no package main globalconfig among its config files) is reported by
    // SY-BUILDPROP (package not applied): it keeps the SY-TIERLIST invalid-tier finding and gets no SY-TIERROLE.
    [Fact]
    public void ProfileProject_NotAppliedWithAnInvalidTier_KeepsTheInvalidTierFindingAndGetsNoTierRole()
    {
        string copy = UseProfileInjectCopy();
        _ = AddTiered("bogus", [], testFlag: string.Empty, packageDir: copy);
        _repo.ReconfigureLast(p => p with
        {
            ConfigFiles = [.. p.ConfigFiles.Where(f => !string.Equals(f, _repo.MainConfigPath, StringComparison.Ordinal))],
        });

        Assert.Empty(TierRoleMessages());
        Assert.Contains(InvalidTier("bogus", role: "test support"), TierListMessages(), StringComparer.Ordinal);
        Assert.Contains(_repo.Build().Findings, f => f.RuleId is "SY-BUILDPROP"
            && string.Equals(f.Message, "the package's Sy11a.Analyzers.globalconfig is not applied", StringComparison.Ordinal)
            && string.Equals(f.Path, "src/App/App.csproj", StringComparison.Ordinal));
    }

    [Fact]
    public void ProfileProductionProject_TierWithALineFeed_IsNeutralisedInTheTierRoleMessage()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("sm\nall", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        string[] messages = TierRoleMessages();

        Assert.Contains(DeclaresTier("App", "sm\\u000Aall"), messages, StringComparer.Ordinal);
        Assert.DoesNotContain(messages, m => m.Contains('\n', StringComparison.Ordinal));
    }

    // N13 slice F: SY-TIERROLE is anchored at the line that declares the tier, so a profile run fails it on the change
    // that added the tier (a finding at the project file's 1:1 was only a bypass in force there).
    [Fact]
    public void ProfileProductionProject_TierInTheProjectFile_IsAnchoredAtItsLine()
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith("    <Sy11aTestTier>small</Sy11aTestTier>"));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Finding finding = TierRoleFinding();

        Assert.Equal(("src/App/App.csproj", 5, 5), (finding.Path, finding.StartLine, finding.StartColumn));
    }

    [Fact]
    public void ProfileProductionProject_TierInADirectoryBuildPropsAbove_IsAnchoredAtThatFileAndLine()
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith());
        _ = _repo.WriteSource(
            "src/Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <Sy11aTestTier>medium</Sy11aTestTier>",
            "  </PropertyGroup>",
            "</Project>");
        string copy = UseProfileInjectCopy();
        AddProfileProject("medium", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Finding finding = TierRoleFinding();

        Assert.Equal(("src/Directory.Build.props", 3, 5), (finding.Path, finding.StartLine, finding.StartColumn));
    }

    [Fact]
    public void ProfileProductionProject_NoInRepositoryDeclaration_FallsBackToTheProjectFileFirstLine()
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith());
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Finding finding = TierRoleFinding();

        Assert.Equal(("src/App/App.csproj", 1, 1), (finding.Path, finding.StartLine, finding.StartColumn));
    }

    // A profile production project declaring tier small whose build recorded it importing `imports` (full paths) after the
    // SDK's targets (#1246 ruling 1).
    private void AddProfileProjectImporting(params string[] imports)
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith());
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);
        _repo.ReconfigureLast(p => p with { Imports = EvidenceBuilder.Imports([EvidenceBuilder.SdkImport, .. imports]) });
    }

    // T1 (#1246 ruling 1): a tier in an in-repository file the project imported from outside its directory chain is
    // anchored at that file's element; base fell back to the project file's 1:1, which a profile run never fails.
    [Fact]
    public void ProfileProductionProject_TierInAnImportedFileOutsideTheChain_IsAnchoredAtThatFileAndLine()
    {
        string build = _repo.WriteSource("Directory.Build.props", "<Project>", "  <Import Project=\"eng/tier.props\" />", "</Project>");
        string tierProps = _repo.WriteSource("eng/tier.props", TestRepo.PropsWith("    <Sy11aTestTier>small</Sy11aTestTier>"));
        AddProfileProjectImporting(build, tierProps);

        Assert.Equal([("eng/tier.props", 3, 5)], TierRoleAnchors());
    }

    // T2, guard: an imported file outside the repository root is no anchor; the finding stays at the project file.
    [Fact]
    public void ProfileProductionProject_TierInAnImportedFileOutsideTheRepository_FallsBackToTheProjectFileFirstLine()
    {
        string outside = _repo.OutsidePath("tier.props");
        File.WriteAllLines(outside, TestRepo.PropsWith("    <Sy11aTestTier>small</Sy11aTestTier>"));
        AddProfileProjectImporting(outside);

        Assert.Equal([("src/App/App.csproj", 1, 1)], TierRoleAnchors());
    }

    // T3, guard: an imported file under the project's obj/ is build output, never an anchor.
    [Fact]
    public void ProfileProductionProject_TierInAnImportedRestoreFileUnderObj_FallsBackToTheProjectFileFirstLine()
    {
        string restoreProps = _repo.WriteSource("src/App/obj/App.csproj.nuget.g.props", TestRepo.PropsWith("    <Sy11aTestTier>small</Sy11aTestTier>"));
        AddProfileProjectImporting(restoreProps);

        Assert.Equal([("src/App/App.csproj", 1, 1)], TierRoleAnchors());
    }

    [Fact]
    public void ProfileProductionProject_ProjectFileNotOnDisk_FallsBackToTheProjectFileFirstLine()
    {
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Finding finding = TierRoleFinding();

        Assert.Equal(("src/App/App.csproj", 1, 1), (finding.Path, finding.StartLine, finding.StartColumn));
    }

    // Every element of the project's own chain is reported, whatever its text and its condition: the value decides which
    // tier is declared, not whether the element declares one.
    [Fact]
    public void ProfileProductionProject_TwoTierElements_IsAnchoredAtEachOfThem()
    {
        _ = _repo.WriteSource(
            "src/App/App.csproj",
            ProjectFileWith("    <Sy11aTestTier Condition=\"'$(Configuration)' == 'Release'\">large</Sy11aTestTier>", "    <Sy11aTestTier>small</Sy11aTestTier>"));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 5, 5), ("src/App/App.csproj", 6, 5)], TierRoleAnchors());
    }

    // The file text is not the evaluated tier "small" in any of these spellings; each element is still the line that
    // declares it, so a profile run fails the change that wrote it.
    [Theory]
    [InlineData("    <Sy11aTestTier>$(T)</Sy11aTestTier>")]
    [InlineData("    <Sy11aTestTier>&#115;mall</Sy11aTestTier>")]
    [InlineData("    <Sy11aTestTier><![CDATA[small]]></Sy11aTestTier>")]
    [InlineData("    <Sy11aTestTier>small<!----></Sy11aTestTier>")]
    public void ProfileProductionProject_TierElementSpelledOtherThanTheTier_IsAnchoredAtItsLine(string element)
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith("    <T>small</T>", element));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 6, 5)], TierRoleAnchors());
    }

    [Fact]
    public void ProfileProductionProject_TierInAnotherProjectOutsideTheChain_FallsBackToTheProjectFileFirstLine()
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith());
        _ = _repo.WriteSource("lib/Other/Other.csproj", ProjectFileWith("    <Sy11aTestTier>small</Sy11aTestTier>"));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 1, 1)], TierRoleAnchors());
    }

    [Fact]
    public void ProfileProductionProject_TierInTheProjectFileAndInADirectoryBuildPropsAbove_IsAnchoredAtBoth()
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith("    <Sy11aTestTier>small</Sy11aTestTier>"));
        _ = _repo.WriteSource(
            "src/Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <Sy11aTestTier>medium</Sy11aTestTier>",
            "  </PropertyGroup>",
            "</Project>");
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 5, 5), ("src/Directory.Build.props", 3, 5)], TierRoleAnchors());
    }

    // On a case-sensitive file system `Src/` is another directory than `src/`: its build files are not imported.
    [Fact]
    public void OnLinux_TierInADirectoryDifferingOnlyByCase_FallsBackToTheProjectFileFirstLine()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the file system is case-sensitive on Linux only");
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith());
        _ = _repo.WriteSource(
            "Src/Directory.Build.props",
            "<Project>",
            "  <PropertyGroup>",
            "    <Sy11aTestTier>small</Sy11aTestTier>",
            "  </PropertyGroup>",
            "</Project>");
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 1, 1)], TierRoleAnchors());
    }

    // An element whose name is the last thing on its line is a legal element MSBuild evaluates. Fails on 922c407c: the
    // indexer dropped the name at the end of the line, so no element was found and the finding fell back to 1:1.
    [Theory]
    [InlineData("      >small</Sy11aTestTier>")]
    [InlineData("      Condition=\"'$(Configuration)' == 'Release'\">small</Sy11aTestTier>")]
    public void ProfileProductionProject_TierElementNameAtTheEndOfItsLine_IsAnchoredAtThatLine(string rest)
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith("    <Sy11aTestTier", rest));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 5, 5)], TierRoleAnchors());
    }

    // Another project's file in a chain directory is a project of its own: it imports nothing into this one. Fails on
    // 922c407c: every build file of a chain directory, project files included, was an anchor.
    [Theory]
    [InlineData("src/App/Other.csproj")]
    [InlineData("src/Tests.csproj")]
    public void ProfileProductionProject_TierInAnotherProjectFileOfTheChain_FallsBackToTheProjectFileFirstLine(string other)
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith());
        _ = _repo.WriteSource(other, ProjectFileWith("    <Sy11aTestTier>small</Sy11aTestTier>"));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 1, 1)], TierRoleAnchors());
    }

    // Pins: the spellings the indexer already found.
    [Theory]
    [InlineData("    <Sy11aTestTier />")]
    [InlineData("    <Sy11aTestTier/>")]
    [InlineData("    <Sy11aTestTier Condition=\"'$(Configuration)' == 'Release'\">small</Sy11aTestTier>")]
    [InlineData("    <sy11atesttier>small</sy11atesttier>")]
    public void ProfileProductionProject_TierElementSpelling_IsAnchoredAtItsLine(string element)
    {
        _ = _repo.WriteSource("src/App/App.csproj", ProjectFileWith(element));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 5, 5)], TierRoleAnchors());
    }

    // Pin: the text on the following lines leaves the anchor at the opening tag's line.
    [Fact]
    public void ProfileProductionProject_TierTextOnTheFollowingLines_IsAnchoredAtTheOpeningLine()
    {
        _ = _repo.WriteSource(
            "src/App/App.csproj",
            ProjectFileWith("    <Sy11aTestTier>", "      small", "    </Sy11aTestTier>"));
        string copy = UseProfileInjectCopy();
        AddProfileProject("small", copy, [Path.Combine(copy, ProductionList)], testFlag: string.Empty);

        Assert.Equal([("src/App/App.csproj", 5, 5)], TierRoleAnchors());
    }

    [Fact]
    public void TestProject_InvalidTierWithALineFeed_IsNeutralisedInTheInvalidTierMessage()
    {
        _ = AddTiered("sm\nall", [PackageFile(TestProjectsList)]);

        string[] messages = TierListMessages();

        Assert.Contains(InvalidTier("sm\\u000Aall"), messages, StringComparer.Ordinal);
        Assert.DoesNotContain(messages, m => m.Contains('\n', StringComparison.Ordinal));
    }

    // ---- the lists at a package folder with another version, and list paths with `..` ----

    [Fact]
    public void ListsInAPackageFolderAtAnotherVersion_AreAllFindings()
    {
        string wrongVersion = Path.Combine(_repo.PackagesRoot, "sy11a.analyzers", "0.0.1", "buildTransitive");
        TestRepo.InstallPackageFiles(wrongVersion);
        _ = AddTiered(
            "small",
            [Path.Combine(wrongVersion, TestProjectsList), Path.Combine(wrongVersion, MediumList), Path.Combine(wrongVersion, SmallList)],
            packageDir: wrongVersion);

        Assert.Equal(
            [TierMissing("small", MediumList), TierMissing("small", SmallList), TestProjectsMissing()],
            TierListMessages());
    }

    [Fact]
    public void ListPathWithADotDotSegment_IsAFindingEvenWhenItResolvesToTheTrustedList()
    {
        string viaDotDot = Path.Combine(_repo.PackageDir, "sub", "..", SmallList);
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), viaDotDot]);

        Assert.Equal([TierMissing("small", SmallList) + $"; {viaDotDot} contains a '.' or '..' segment"], TierListMessages());
    }

    [Theory]
    [InlineData("/sub/../", "contains a '.' or '..' segment", false)]
    [InlineData("\\", "contains '\\', which is not a path separator on this platform", true)]
    public void ListPathWithAnUntrustedSpelling_NamesThePathAndTheReason(string joiner, string reason, bool unixOnly)
    {
        Assert.SkipWhen(unixOnly && OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string spelled = _repo.PackageDir + joiner + SmallList;
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), spelled]);

        Assert.Equal([TierMissing("small", SmallList) + $"; {spelled.Replace("\\", "\\\\", StringComparison.Ordinal)} {reason}"], TierListMessages());
    }

    // #867: a list spelled with a `..` after a link (or a missing directory) keeps the spelling at intake and is refused, naming it.
    [Theory]
    [InlineData("link")]
    [InlineData("missing")]
    public void OnUnix_ListSpelledWithADotDotThatIntakeKeptRaw_NamesThePathAndTheReason(string kind)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string spelled = _repo.PackageSpellingBehind(kind, SmallList);
        string intake = TrustPathProbe.Of(spelled, projectDirectory: null);
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), intake]);

        Assert.Equal(spelled, intake);
        Assert.Equal([TierMissing("small", SmallList) + $"; {spelled} contains a '.' or '..' segment"], TierListMessages());
    }

    // #867: with no link before the `..` the intake collapses the spelling and the list is the package's own.
    [Fact]
    public void OnUnix_ListSpelledWithADotDotAndNoLink_CollapsesAtIntakeAndIsClean()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string sub = Path.Combine(_repo.PackageDir, "sub");
        _ = Directory.CreateDirectory(sub);
        string intake = TrustPathProbe.Of(sub + "/../" + SmallList, projectDirectory: null);
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), intake]);

        Assert.Equal(PackageFile(SmallList), intake);
        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void PackageFolderWithADotDotSegment_MakesEveryListAFinding()
    {
        string viaDotDot = Path.Combine(_repo.PackageDir, "..", "buildTransitive");
        _ = AddTiered(
            "small",
            [Path.Combine(viaDotDot, TestProjectsList), Path.Combine(viaDotDot, MediumList), Path.Combine(viaDotDot, SmallList)],
            packageDir: viaDotDot);

        const string Reason = "contains a '.' or '..' segment";
        Assert.Equal(
            [
                TierMissing("small", MediumList) + $"; {Path.Combine(viaDotDot, MediumList)} {Reason}",
                TierMissing("small", SmallList) + $"; {Path.Combine(viaDotDot, SmallList)} {Reason}",
                TestProjectsMissing() + $"; {Path.Combine(viaDotDot, TestProjectsList)} {Reason}",
            ],
            TierListMessages());
    }

    // ---- the CompilerVisibleProperty entries ----

    [Theory]
    [InlineData("Sy11aTestTier")]
    [InlineData("IsTestProject")]
    [InlineData("IsTestingPlatformApplication")]
    [InlineData("Sy11aShapeComputed")]
    [InlineData("Sy11aShapeHasXunit3")]
    [InlineData("Sy11aShapeXunit3Inline")]
    [InlineData("Sy11aShapeXunit3Version")]
    [InlineData("Sy11aShapeTargetFrameworks")]
    [InlineData("Sy11aShapeReferenceTargetFrameworks")]
    [InlineData("Sy11aShapeMtpProperties")]
    [InlineData("Sy11aShapeHasCoverletMtp")]
    [InlineData("Sy11aShapeCoverletMtpInline")]
    [InlineData("Sy11aShapeCoverletMtpVersion")]
    public void TestProject_WithoutOneOfTheCompilerVisibleProperties_IsAFindingNamingIt(string missing)
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)], visibleProperties: [.. _allVisibleProperties.Where(n => n != missing)]);

        Assert.Equal([VisibleMissing(missing)], TierListMessages());
    }

    [Fact]
    public void TestProject_WithoutAnyCompilerVisibleProperty_IsOneFindingNamingAllThirteen()
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)], visibleProperties: []);

        Assert.Equal([VisibleMissing(string.Join(", ", _allVisibleProperties))], TierListMessages());
    }

    [Fact]
    public void CompilerVisibleProperties_AreMatchedWithoutRegardToCase()
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)], visibleProperties: [.. _allVisibleProperties.Select(n => n.ToUpperInvariant())]);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void TestSupport_WithoutTheCompilerVisibleProperties_IsAFinding()
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)], testFlag: string.Empty, visibleProperties: ["IsTestProject"]);

        Assert.Equal([VisibleMissing(string.Join(", ", _allVisibleProperties.Where(n => n is not "IsTestProject")))], TierListMessages());
    }

    // ---- the stamp ----

    [Fact]
    public void ValidTier_WithoutTheStampAmongTheCompileFiles_IsAFinding()
    {
        _ = AddTiered("large", [PackageFile(TestProjectsList)], compileFiles: []);

        Assert.Equal([StampMissing("large")], TierListMessages());
    }

    [Fact]
    public void ValidTier_WithOtherCompileFilesOnly_IsAFinding()
    {
        string other = _repo.WriteSource("src/App/obj/Debug/net10.0/Other.g.cs", StampLine("large"));
        _ = AddTiered("large", [PackageFile(TestProjectsList)], compileFiles: [other]);

        Assert.Equal([StampMissing("large")], TierListMessages());
    }

    public static TheoryData<string, string> WrongStampContents()
    {
        return new()
        {
            { "large", StampLine("small") + "\n" },
            { "small", StampLine("large") + "\n" },
            { "large", StampLine("large") + "\n" + StampLine("large") + "\n" },
            { "large", StampLine("large") + "\nclass Injected { }\n" },
            { "large", "[assembly: System.Reflection.AssemblyMetadata(\"Sy11aTestTier\", \"large \")]\n" },
            { "large", "[assembly: System.Reflection.AssemblyMetadata(\"Other\", \"large\")]\n" },
            { "large", "// " + StampLine("large") + "\n" },
            { "large", string.Empty },
        };
    }

    [Theory]
    [MemberData(nameof(WrongStampContents))]
    public void Stamp_WithTheWrongContent_IsAFinding(string tier, string content)
    {
        string stamp = Path.Combine(IntermediateDir(), StampName);
        _ = Directory.CreateDirectory(IntermediateDir());
        File.WriteAllText(stamp, content);
        _ = AddTiered(tier, [PackageFile(TestProjectsList), PackageFile(MediumList), PackageFile(SmallList)], compileFiles: [stamp]);

        Assert.Equal([StampMissing(tier)], TierListMessages());
    }

    [Fact]
    public void Stamp_OutsideTheRecordedIntermediateDirectories_IsAFinding()
    {
        string elsewhere = _repo.WriteSource($"src/App/generated/{StampName}", StampLine("large"));
        _ = AddTiered("large", [PackageFile(TestProjectsList)], compileFiles: [elsewhere]);

        Assert.Equal([StampMissing("large")], TierListMessages());
    }

    [Fact]
    public void Stamp_OfASiblingProject_IsAFinding()
    {
        string sibling = _repo.WriteSource($"src/Other/obj/Debug/net10.0/{StampName}", StampLine("large"));
        _ = AddTiered("large", [PackageFile(TestProjectsList)], compileFiles: [sibling]);

        Assert.Equal([StampMissing("large")], TierListMessages());
    }

    [Fact]
    public void Stamp_ThatDoesNotExistOnDisk_IsAFinding()
    {
        string gone = Path.Combine(IntermediateDir(), StampName);
        _ = AddTiered("large", [PackageFile(TestProjectsList)], compileFiles: [gone]);

        Assert.Equal([StampMissing("large")], TierListMessages());
    }

    [Fact]
    public void Stamp_ThatCannotBeRead_IsAFinding()
    {
        // A directory under the stamp's name cannot be read as a file.
        string unreadable = Path.Combine(IntermediateDir(), StampName);
        _ = Directory.CreateDirectory(unreadable);
        _ = AddTiered("large", [PackageFile(TestProjectsList)], compileFiles: [unreadable]);

        Assert.Equal([StampMissing("large")], TierListMessages());
    }

    [Fact]
    public void InvalidTier_NeedsNoStamp()
    {
        _ = AddTiered("huge", [PackageFile(TestProjectsList)], compileFiles: []);

        Assert.Equal([InvalidTier("huge")], TierListMessages());
    }

    // ---- build_property keys in analyzer config files ----

    private string ConfigFinding(string relativePath, params string[] lines)
    {
        string file = _repo.WriteSource(relativePath, lines);
        _ = AddTiered("small", AllLists(), configFiles: [file]);
        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal("error", finding.Level);
        return finding.Message + " @ " + FindingFormat.Where(finding);
    }

    [Theory]
    [InlineData("Sy11aTestTier", "large")]
    [InlineData("IsTestProject", "false")]
    [InlineData("IsTestingPlatformApplication", "false")]
    [InlineData("Sy11aShapeComputed", "true")]
    [InlineData("Sy11aShapeHasXunit3", "true")]
    [InlineData("Sy11aShapeXunit3Inline", "false")]
    [InlineData("Sy11aShapeXunit3Version", "4.0.0")]
    [InlineData("Sy11aShapeTargetFrameworks", "net10.0")]
    [InlineData("Sy11aShapeReferenceTargetFrameworks", "Lib=net10.0")]
    [InlineData("Sy11aShapeMtpProperties", "TestingPlatformDotnetTestSupport")]
    [InlineData("Sy11aShapeHasCoverletMtp", "true")]
    [InlineData("Sy11aShapeCoverletMtpInline", "false")]
    [InlineData("Sy11aShapeCoverletMtpVersion", CoverletMtpVersion)]
    [InlineData("Sy11aProfileMode", "true")]
    public void EditorConfigWithATierInput_IsABuildPropFinding(string key, string value)
    {
        string where = ConfigFinding(".editorconfig", "root = true", "[*.cs]", $"build_property.{key} = {value}");

        Assert.Equal(
            $"build_property.{key} = {value} sets what the analyzers read for {key}; only the project's generated editorconfig may carry it @ .editorconfig:3:1",
            where);
    }

    [Fact]
    public void GlobalConfigWithAShapeFact_IsABuildPropFinding()
    {
        string where = ConfigFinding("tools/spoof.globalconfig", "is_global = true", "global_level = 1000", "build_property.Sy11aShapeComputed = true");

        Assert.Equal(
            "build_property.Sy11aShapeComputed = true sets what the analyzers read for Sy11aShapeComputed; only the project's generated editorconfig may carry it @ tools/spoof.globalconfig:3:1",
            where);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GlobalConfigWithTheProfileModeSignal_IsABuildPropFindingAlsoUnderSelfPolicy(bool selfPolicy)
    {
        _repo.SelfPolicy = selfPolicy;

        string where = ConfigFinding("tools/spoof.globalconfig", "is_global = true", "global_level = 1000", "build_property.Sy11aProfileMode = true");

        Assert.Equal(
            "build_property.Sy11aProfileMode = true sets what the analyzers read for Sy11aProfileMode; only the project's generated editorconfig may carry it @ tools/spoof.globalconfig:3:1",
            where);
    }

    [Fact]
    public void GlobalConfigWithATierInput_IsABuildPropFinding()
    {
        string where = ConfigFinding("tools/spoof.globalconfig", "is_global = true", "global_level = 1000", "build_property.Sy11aTestTier = large");

        Assert.Equal(
            "build_property.Sy11aTestTier = large sets what the analyzers read for Sy11aTestTier; only the project's generated editorconfig may carry it @ tools/spoof.globalconfig:3:1",
            where);
    }

    [Fact]
    public void ProjectsOwnGeneratedEditorConfig_MayCarryTheTierInputs()
    {
        _ = AddTiered("small", AllLists());

        Assert.Contains("build_property.Sy11aTestTier = small", File.ReadAllLines(GeneratedPath()), StringComparer.Ordinal);
        Assert.Empty(_repo.Build().Findings);
    }

    [Theory]
    [InlineData("src/App/obj/Debug/net10.0/Other.GeneratedMSBuildEditorConfig.editorconfig")]
    [InlineData("src/App/tools/App.GeneratedMSBuildEditorConfig.editorconfig")]
    [InlineData("src/App/obj/Debug/net10.0/App.editorconfig")]
    [InlineData("src/App/obj/App.GeneratedMSBuildEditorConfig.editorconfig")]
    [InlineData("src/App/obj/Debug/net10.0/app.generatedmsbuildeditorconfig.editorconfig")]
    [InlineData("src/App/obj/Debug/net10.0/App.GeneratedMSBuildEditorConfig.EDITORCONFIG")]
    public void GeneratedEditorConfigOfAnotherNameOrFolder_IsNotExempt(string relative)
    {
        string file = _repo.WriteSource(relative, "is_global = true", "build_property.Sy11aTestTier = large");
        _ = AddTiered("small", AllLists(), configFiles: [file]);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal(relative + ":2:1", FindingFormat.Where(finding));
    }

    // ---- the project's generated editorconfig must be the recorded one and say what was recorded ----

    [Fact]
    public void GeneratedEditorConfig_NotWrittenToDisk_IsAFinding()
    {
        _ = AddTiered("small", AllLists(), writeGenerated: false);

        Assert.Equal(
            [$"the generated editorconfig {GeneratedPath()} is missing or unreadable for App"],
            TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_RecordedButNotAmongTheConfigFiles_IsAFinding()
    {
        _ = AddTiered("small", AllLists(), listGenerated: false);

        Assert.Equal(
            [$"the generated editorconfig {GeneratedPath()} is not among the config files the build fed to the compiler for App"],
            TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_NotRecordedAtAll_IsAFinding()
    {
        _ = AddTiered("small", AllLists(), recordGenerated: false);

        Assert.Equal(
            ["the analyzers' tier inputs require the SDK-generated editorconfig; App records no GeneratedMSBuildEditorConfigFile path"],
            TierListMessages());
    }

    // ---- per #572: the generated editorconfig is read from the trust check's snapshot when the run has one ----

    // A snapshot that holds the given generated editorconfig lines and, from the disk, the package's generated-code
    // editorconfig, which every healthy project lists as well.
    private ConfigFileSnapshot SnapshotOf(string[]? generatedLines)
    {
        ConfigFileSnapshot snapshot = new();
        _repo.SyncGeneratedCodeConfigs();
        string packageConfig = _repo.GeneratedCodeConfigPath("App");
        snapshot.Add(packageConfig, File.ReadAllBytes(packageConfig));

        // The trust check reads every listed config file, the package's main globalconfig included; IsPackageApplied (#594)
        // decides on it through the snapshot.
        snapshot.Add(_repo.MainConfigPath, File.ReadAllBytes(_repo.MainConfigPath));
        if (generatedLines is not null)
        {
            snapshot.Add(GeneratedPath(), Encoding.UTF8.GetBytes(string.Join('\n', generatedLines)));
        }

        return snapshot;
    }

    [Fact]
    public void GeneratedEditorConfig_BadOnDiskButGoodInTheSnapshot_FollowsTheSnapshot()
    {
        _ = AddTiered("small", AllLists(), generatedLines: GeneratedLines("medium", "true", string.Empty));
        _repo.ConfigFiles = SnapshotOf(GeneratedLines("small", "true", string.Empty));

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void GeneratedEditorConfig_GoodOnDiskButBadInTheSnapshot_FollowsTheSnapshot()
    {
        _ = AddTiered("small", AllLists());
        _repo.ConfigFiles = SnapshotOf(GeneratedLines("medium", "true", string.Empty));

        Assert.Equal([GeneratedMismatch(GeneratedPath(), "build_property.Sy11aTestTier")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_ReadableOnDiskButNotInTheSnapshot_IsMissingOrUnreadable()
    {
        _ = AddTiered("small", AllLists());
        _repo.ConfigFiles = SnapshotOf(generatedLines: null);

        Assert.True(File.Exists(GeneratedPath()));
        Assert.Equal(
            [$"the generated editorconfig {GeneratedPath()} is missing or unreadable for App"],
            TierListMessages());
    }

    // #593: the profile-mode signal scan (ScanProfileModeSignal) reads the generated editorconfig through the same
    // snapshot as the tier scan; these rows pin that for the untiered production project.
    [Fact]
    public void ProfileModeSignal_OnDiskButNotInTheSnapshot_IsNotAFinding()
    {
        string[] clean = GeneratedLines(string.Empty, string.Empty, string.Empty);
        _ = AddProfileModeProject(tiered: false, [.. clean, "build_property.Sy11aProfileMode = true"]);
        _repo.ConfigFiles = SnapshotOf(clean);

        Assert.Empty(TierListMessages());
    }

    [Fact]
    public void ProfileModeSignal_InTheSnapshotButNotOnDisk_IsAFinding()
    {
        string[] clean = GeneratedLines(string.Empty, string.Empty, string.Empty);
        _ = AddProfileModeProject(tiered: false, clean);
        _repo.ConfigFiles = SnapshotOf([.. clean, "build_property.Sy11aProfileMode = true"]);

        Assert.Equal([GeneratedMismatch(GeneratedPath(), "build_property.Sy11aProfileMode")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithAnotherTier_IsAFindingNamingTheKey()
    {
        _ = AddTiered("small", AllLists(), generatedLines: GeneratedLines("medium", "true", string.Empty));

        Assert.Equal([GeneratedMismatch(GeneratedPath(), "build_property.Sy11aTestTier")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithATierOfAnotherCase_IsAFinding()
    {
        _ = AddTiered("small", AllLists(), generatedLines: GeneratedLines("Small", "true", string.Empty));

        Assert.Equal([GeneratedMismatch(GeneratedPath(), "build_property.Sy11aTestTier")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithAnotherIsTestProject_IsAFindingNamingTheKey()
    {
        _ = AddTiered("small", AllLists(), generatedLines: GeneratedLines("small", "false", string.Empty));

        Assert.Equal([GeneratedMismatch(GeneratedPath(), "build_property.IsTestProject")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithSeveralWrongValues_IsOneFindingNamingAllKeys()
    {
        _ = AddTiered("small", AllLists(), generatedLines: GeneratedLines("medium", "false", string.Empty));

        Assert.Equal(
            [GeneratedMismatch(GeneratedPath(), "build_property.Sy11aTestTier, build_property.IsTestProject")],
            TierListMessages());
    }

    [Theory]
    [InlineData("build_property.Sy11aTestTier")]
    [InlineData("build_property.IsTestProject")]
    [InlineData("build_property.IsTestingPlatformApplication")]
    [InlineData("build_property.Sy11aShapeComputed")]
    [InlineData("build_property.Sy11aShapeHasXunit3")]
    [InlineData("build_property.Sy11aShapeXunit3Inline")]
    [InlineData("build_property.Sy11aShapeXunit3Version")]
    [InlineData("build_property.Sy11aShapeTargetFrameworks")]
    [InlineData("build_property.Sy11aShapeReferenceTargetFrameworks")]
    [InlineData("build_property.Sy11aShapeMtpProperties")]
    [InlineData("build_property.Sy11aShapeHasCoverletMtp")]
    [InlineData("build_property.Sy11aShapeCoverletMtpInline")]
    [InlineData("build_property.Sy11aShapeCoverletMtpVersion")]
    public void GeneratedEditorConfig_WithAKeyMissing_IsAFindingNamingTheKey(string missing)
    {
        string[] lines = [.. GeneratedLines("small", "true", string.Empty).Where(l => !l.StartsWith(missing + " ", StringComparison.Ordinal))];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([GeneratedMismatch(GeneratedPath(), missing)], TierListMessages());
    }

    private string NotGlobal(string project = "App") =>
        $"the generated editorconfig {GeneratedPath(project)} is not marked is_global = true for {project}";

    private string ForeignLine(int number, string text, string project = "App") =>
        $"the generated editorconfig {GeneratedPath(project)} carries a line the SDK does not write for {project} at {number.ToString(System.Globalization.CultureInfo.InvariantCulture)}: {text}";

    [Fact]
    public void GeneratedEditorConfig_WithAKeyOnlyInASection_IsAForeignSectionHeaderFinding()
    {
        string[] lines = ["is_global = true", "build_property.IsTestProject = true", "build_property.IsTestingPlatformApplication = ", "[*.cs]", "build_property.Sy11aTestTier = small"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        // The header is foreign and so is every key inside a section that is not a full-path one; the value comparison
        // is skipped (fail closed).
        Assert.Equal([ForeignLine(4, "[*.cs]"), ForeignLine(5, "build_property.Sy11aTestTier = small")], TierListMessages());
    }

    [Theory]
    [InlineData("no is_global line at all")]
    [InlineData("is_global = false")]
    [InlineData("IS_GLOBAL = FALSE")]
    [InlineData("is_global = yes")]
    public void GeneratedEditorConfig_NotMarkedGlobal_IsAFinding(string isGlobalLine)
    {
        string[] body = [.. GeneratedLines("small", "true", string.Empty).Skip(1)];
        string[] lines = isGlobalLine.StartsWith("no ", StringComparison.Ordinal) ? body : [isGlobalLine, .. body];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([NotGlobal()], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithIsGlobalOnlyInASection_IsNotGlobalAndHasAForeignHeader()
    {
        string[] lines = ["build_property.Sy11aTestTier = small", "build_property.IsTestProject = true", "build_property.IsTestingPlatformApplication = ", "[*.cs]", "is_global = true"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        // TierListMessages orders ordinally, and "carries" sorts before "is not marked".
        Assert.Equal([ForeignLine(4, "[*.cs]"), ForeignLine(5, "is_global = true"), NotGlobal()], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithTheLastIsGlobalFalse_IsNotGlobal()
    {
        string[] lines = [.. GeneratedLines("small", "true", string.Empty), "is_global = false"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([NotGlobal()], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithForeignSectionlessKeys_IsOneFindingPerLine()
    {
        string[] lines = [.. GeneratedLines("small", "true", string.Empty), "root = true", "dotnet_diagnostic.SYT0001.severity = none"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal(
            [ForeignLine(GeneratedLineCount + 1, "root = true"), ForeignLine(GeneratedLineCount + 2, "dotnet_diagnostic.SYT0001.severity = none")],
            TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithABuildMetadataLine_IsAForeignLineFinding()
    {
        string[] lines = [.. GeneratedLines("small", "true", string.Empty), "build_metadata.AdditionalFiles.Foo = bar"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([ForeignLine(GeneratedLineCount + 1, "build_metadata.AdditionalFiles.Foo = bar")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithASectionHeader_IsAForeignLineFinding()
    {
        string[] lines = [.. GeneratedLines("small", "true", string.Empty), "[*.cs]"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([ForeignLine(GeneratedLineCount + 1, "[*.cs]")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithAnUnparseableLine_IsAForeignLineFinding()
    {
        string[] lines = [.. GeneratedLines("small", "true", string.Empty), "this is not a setting"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([ForeignLine(GeneratedLineCount + 1, "this is not a setting")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_NotGlobalAndForeign_ReportsBothAndSkipsTheComparison()
    {
        string[] lines = ["root = true", "build_property.Sy11aTestTier = medium", "build_property.IsTestProject = true", "build_property.IsTestingPlatformApplication = "];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([ForeignLine(1, "root = true"), NotGlobal()], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_AsTheSdkWritesIt_WithEmptyValuesCommentsAndDuplicateKeys_IsClean()
    {
        string[] lines =
        [
            "is_global = true",
            "build_property.TargetFramework = net10.0",
            "# a comment",
            "build_property.Sy11aTestTier = small",
            "build_property.IsTestProject = true",
            "build_property.IsTestingPlatformApplication = ",
            .. _shapeProperties.Select(name => $"build_property.{name} = "),
            "build_property.TargetFramework = net10.0",
            "build_property.SomeOther = ",
        ];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void GeneratedEditorConfig_WithAnEmptyIsTestProjectValueAndTrailingSpace_IsClean()
    {
        _ = AddTiered("small", AllLists(), testFlag: string.Empty, generatedLines: GeneratedLines("small", string.Empty, string.Empty));

        Assert.Empty(_repo.Build().Findings);
    }

    // A package's buildTransitive props make the SDK write the profile-mode signal into the generated editorconfig; it is the
    // expected value only while the profile inject is the run's policy (0006 R-050a).
    // The signal is checked for every compiled project (ScanProfileModeSignal), so the same cases run for a tiered test
    // project and for an untiered production project; each flagged case yields exactly one finding, never a duplicate.
    [Theory]
    [InlineData(true, false, "true", true)]
    [InlineData(true, false, "TRUE", true)]
    [InlineData(true, false, "false", false)]
    [InlineData(true, false, "", false)]
    [InlineData(true, true, "true", false)]
    [InlineData(true, true, "TRUE", false)]
    [InlineData(false, false, "true", true)]
    [InlineData(false, false, "TRUE", true)]
    [InlineData(false, false, "True", true)]
    [InlineData(false, false, "false", false)]
    [InlineData(false, false, "", false)]
    [InlineData(false, true, "true", false)]
    [InlineData(false, true, "TRUE", false)]
    [InlineData(false, true, "false", false)]
    [InlineData(false, true, "", false)]
    public void GeneratedEditorConfig_WithTheProfileModeSignal_IsAFindingOnlyWithoutTheInject(bool tiered, bool injectActive, string value, bool flagged)
    {
        using InjectLayout layout = new();
        _repo.Inject = injectActive ? layout.Policy("inject.globalconfig", "hash") : null;
        string[] lines = [.. GeneratedLines(tiered ? "small" : string.Empty, tiered ? "true" : string.Empty, string.Empty), $"build_property.Sy11aProfileMode = {value}"];
        _ = AddProfileModeProject(tiered, lines);

        string[] expected = flagged ? [GeneratedMismatch(GeneratedPath(), "build_property.Sy11aProfileMode")] : [];
        Assert.Equal(expected, TierListMessages());
    }

    // A foreign (non build_property) line in a production project's generated editorconfig is not this check's business, but
    // it must not hide the signal.
    [Fact]
    public void GeneratedEditorConfig_OfAProductionProject_WithTheSignalAndAForeignLine_IsStillFlagged()
    {
        string[] lines = [.. GeneratedLines(string.Empty, string.Empty, string.Empty), "root = true", "build_property.Sy11aProfileMode = true", "[*.cs]"];
        _ = AddProfileModeProject(tiered: false, lines);

        Assert.Equal([GeneratedMismatch(GeneratedPath(), "build_property.Sy11aProfileMode")], TierListMessages());
    }

    // Roslyn treats any section-less is_global key as global, so `is_global = false` plus the signal would still reach the
    // analyzer: the signal check fails closed with the shared not-global message (one finding, the two scans merge).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeneratedEditorConfig_NotGlobalWithTheProfileModeSignal_IsOneNotGlobalFinding(bool tiered)
    {
        string[] lines = [.. GeneratedLines(tiered ? "small" : string.Empty, tiered ? "true" : string.Empty, string.Empty), "build_property.Sy11aProfileMode = true"];
        lines[0] = "is_global = false";
        _ = AddProfileModeProject(tiered, lines);

        Assert.Equal([NotGlobal()], TierListMessages());
    }

    private CompiledProject AddProfileModeProject(bool tiered, string[] generatedLines)
    {
        if (tiered)
        {
            return AddTiered("small", AllLists(), generatedLines: generatedLines);
        }

        return AddTiered(tier: null, additionalFiles: [PackageFile(ProductionList)], testFlag: string.Empty, generatedLines: generatedLines);
    }

    private static string SwitchMessage(string value, string project = "App") =>
        $"the analyzers' tier inputs require the SDK-generated editorconfig; {project} records GenerateMSBuildEditorConfigFile '{value}'";

    [Theory]
    [InlineData("false", "false")]
    [InlineData("False ", "False ")] // flipped by #1246 ruling 3: the recorded value is shown untrimmed, as MSBuild compares it
    [InlineData("True ", "True ")] // U3, moved from the EmptyOrTrue row by #1246 ruling 3: the SDK's `== 'true'` is untrimmed
    [InlineData("\n  true\n", "\\u000A  true\\u000A")]
    [InlineData("0", "0")]
    [InlineData("no", "no")]
    [InlineData("$(X)", "$(X)")]
    public void RecordedGeneratorSwitch_NotEmptyOrTrue_IsAFindingNamingTheValue(string recorded, string shown)
    {
        _ = AddTiered("small", AllLists(), generatorSwitch: recorded);

        Assert.Equal([SwitchMessage(shown)], TierListMessages());
    }

    [Theory]
    [InlineData("TRUE")]
    [InlineData("true")]
    [InlineData("")]
    public void RecordedGeneratorSwitch_EmptyOrTrue_IsClean(string recorded)
    {
        _ = AddTiered("small", AllLists(), generatorSwitch: recorded);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void GeneratedEditorConfig_WithADuplicatedKeyWhoseLastValueDiffers_TheLastValueWinsAndMismatches()
    {
        string[] lines = [.. GeneratedLines("small", "true", string.Empty), "build_property.Sy11aTestTier = large"];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Equal([GeneratedMismatch(GeneratedPath(), "build_property.Sy11aTestTier")], TierListMessages());
    }

    [Fact]
    public void GeneratedEditorConfig_WithADuplicatedKeyWhoseLastValueMatches_IsClean()
    {
        string[] lines = ["is_global = true", "build_property.Sy11aTestTier = large", .. GeneratedLines("small", "true", string.Empty).Skip(1)];
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void GeneratedEditorConfig_WithBooleansDifferingOnlyInCase_IsClean()
    {
        _ = AddTiered("small", AllLists(), generatedLines: GeneratedLines("small", "TRUE", string.Empty));

        Assert.Empty(_repo.Build().Findings);
    }

    // ---- item-metadata sections the SDK writes for CompilerVisibleItemMetadata ----

    private static string[] SdkLinesWithSections(params string[] sections) =>
        [.. GeneratedLines("small", "true", string.Empty), string.Empty, .. sections];

    [Fact]
    public void GeneratedEditorConfig_WithFullPathItemMetadataSections_IsClean()
    {
        string first = _repo.FullPath("src/App/a.txt");
        string second = _repo.FullPath("src/App/dir/b.txt");
        string third = _repo.FullPath("src/App/c.txt");
        string[] lines = SdkLinesWithSections(
            $"[{first}]",
            "build_metadata.AdditionalFiles.SomeName = value",
            "build_metadata.AdditionalFiles.Other = ",
            $"[{second}]",
            "build_metadata.AdditionalFiles.SomeName = ",
            "build_metadata.AdditionalFiles.Other = x y",
            $"[{third}]",
            "build_metadata.AdditionalFiles.SomeName = ");
        _ = AddTiered("small", AllLists(), generatedLines: lines);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void GeneratedEditorConfig_WithASemicolonInTheItemPath_IsClean()
    {
        string path = _repo.FullPath("src/App;Dir/a.txt");
        _ = AddTiered("small", AllLists(), generatedLines: SdkLinesWithSections($"[{path}]", "build_metadata.AdditionalFiles.SomeName = value"));

        Assert.Empty(_repo.Build().Findings);
    }

    // The SDK writes the path unescaped, so a '#' makes a header that is not a section: the documented fail-closed false positive.
    [Fact]
    public void GeneratedEditorConfig_WithAHashInTheItemPath_IsForeignLineFindings()
    {
        string header = $"[{_repo.FullPath("src/C#/a.txt")}]";
        const string Metadata = "build_metadata.AdditionalFiles.SomeName = value";
        _ = AddTiered("small", AllLists(), generatedLines: SdkLinesWithSections(header, Metadata));

        Assert.Equal([ForeignLine(GeneratedLineCount + 2, header), ForeignLine(GeneratedLineCount + 3, Metadata)], TierListMessages());
    }

    // `lines` are '|'-separated and appended after the GeneratedLineCount lines of GeneratedLines (so the first is line GeneratedLineCount + 1), ABS stands
    // for a full path; `foreign` lists the 0-based indexes into `lines` that must be reported.
    [Theory]
    [InlineData("[*.cs]", "0")]
    [InlineData("[*.cs]|build_metadata.AdditionalFiles.X = 1", "0,1")]
    [InlineData("[**/a.txt]|build_metadata.AdditionalFiles.X = 1", "0,1")]
    [InlineData("[src/a.txt]|build_metadata.AdditionalFiles.X = 1", "0,1")]
    [InlineData("[a.txt]|build_metadata.AdditionalFiles.X = 1", "0,1")]
    [InlineData("[ABS]|build_property.Sy11aTestTier = small", "1")]
    [InlineData("[ABS]|build_metadata.AdditionalFiles.X = 1|build_property.Other = 1", "2")]
    [InlineData("[ABS]|is_global = true", "1")]
    [InlineData("[ABS]|build_metadata.AdditionalFiles = 1", "1")]
    [InlineData("[ABS]|build_metadata..X = 1", "1")]
    [InlineData("[ABS]|build_metadata.AdditionalFiles. = 1", "1")]
    [InlineData("[ABS]|dotnet_diagnostic.SYT0001.severity = none", "1")]
    [InlineData("build_metadata.AdditionalFiles.X = 1", "0")]
    public void GeneratedEditorConfig_WithAForeignSectionShape_IsOneForeignLineFindingPerLine(string lines, string foreign)
    {
        string absolute = _repo.FullPath("src/App/a.txt");
        string[] replaced = [.. lines.Split('|').Select(l => l.Replace("ABS", absolute, StringComparison.Ordinal))];
        _ = AddTiered("small", AllLists(), generatedLines: [.. GeneratedLines("small", "true", string.Empty), .. replaced]);

        Assert.Equal(
            [.. foreign.Split(',').Select(i => int.Parse(i, System.Globalization.CultureInfo.InvariantCulture)).Select(i => ForeignLine(GeneratedLineCount + 1 + i, replaced[i]))],
            TierListMessages());
    }

    // ---- evaluation-time versus run-time tier inputs ----

    private static string EvalDifference(params string[] differences) =>
        $"App's evaluation-time tier inputs differ from the values recorded at compile time: {string.Join("; ", differences)}; if this is a legitimate difference, set the property explicitly in the project file";

    [Theory]
    [InlineData("false", null, null, "IsTestProject evaluated 'false' but the build recorded 'true'")]
    [InlineData(null, "true", null, "IsTestingPlatformApplication evaluated 'true' but the build recorded ''")]
    [InlineData(null, null, "medium", "Sy11aTestTier evaluated 'medium' but the build recorded 'small'")]
    [InlineData("", null, null, "IsTestProject evaluated '' but the build recorded 'true'")]
    [InlineData(null, null, "", "Sy11aTestTier evaluated '' but the build recorded 'small'")]
    public void EvaluationTimeInputDifferingFromRunTime_IsATierListFindingNamingIt(
        string? evalTest, string? evalPlatform, string? evalTier, string difference)
    {
        _ = AddTiered(
            "small",
            AllLists(),
            evalIsTestProject: evalTest,
            evalIsTestingPlatformApplication: evalPlatform,
            evalTier: evalTier);

        Assert.Equal([EvalDifference(difference)], TierListMessages());
    }

    [Fact]
    public void SeveralEvaluationTimeInputsDiffering_AreOneFindingNamingAllInOrder()
    {
        _ = AddTiered(
            "small",
            AllLists(),
            evalIsTestProject: "false",
            evalIsTestingPlatformApplication: "true",
            evalTier: "large");

        Assert.Equal(
            [
                EvalDifference(
                    "IsTestProject evaluated 'false' but the build recorded 'true'",
                    "IsTestingPlatformApplication evaluated 'true' but the build recorded ''",
                    "Sy11aTestTier evaluated 'large' but the build recorded 'small'"),
            ],
            TierListMessages());
    }

    // The whitespace rows moved to EvaluationTimeBooleanDifferingInWhitespace_IsATierListFindingNamingIt by #1246 ruling 3:
    // a target that re-pads a flag between evaluation and the compile is a real difference (MSBuild compares untrimmed).
    [Theory]
    [InlineData("IsTestProject", "TRUE")]
    [InlineData("IsTestProject", "True")]
    [InlineData("IsTestingPlatformApplication", "TRUE")]
    public void EvaluationTimeBooleanDifferingOnlyInCase_IsClean(string testFlag, string evaluated)
    {
        AddEvaluatedFlag(testFlag, evaluated);

        Assert.Empty(_repo.Build().Findings);
    }

    // U8 (#1246 ruling 3): the boolean inputs are compared untrimmed, so whitespace alone is a difference.
    [Theory]
    [InlineData("IsTestProject", " true ", "IsTestProject evaluated ' true ' but the build recorded 'true'")]
    [InlineData("IsTestProject", "\ttrue\t", "IsTestProject evaluated '\\u0009true\\u0009' but the build recorded 'true'")]
    [InlineData("IsTestingPlatformApplication", " True ", "IsTestingPlatformApplication evaluated ' True ' but the build recorded 'true'")]
    public void EvaluationTimeBooleanDifferingInWhitespace_IsATierListFindingNamingIt(string testFlag, string evaluated, string difference)
    {
        AddEvaluatedFlag(testFlag, evaluated);

        Assert.Equal([EvalDifference(difference)], TierListMessages());
    }

    // A tier-small test project flagged by `testFlag` at run time whose evaluation recorded `evaluated` for that flag.
    private void AddEvaluatedFlag(string testFlag, string evaluated)
    {
        _ = testFlag is "IsTestProject"
            ? AddTiered("small", AllLists(), testFlag, evalIsTestProject: evaluated)
            : AddTiered("small", AllLists(), testFlag, evalIsTestingPlatformApplication: evaluated);
    }

    // G2 (#1246 ruling 3), guard: the package reads the tier trimmed (`$(Sy11aTestTier.Trim())`), so a padded tier stays the
    // tier; this pin and TierWithSurroundingWhitespace_IsReadTrimmedAndStillNeedsItsLists hold it.
    [Fact]
    public void EvaluatedTierWithSurroundingWhitespace_IsClean()
    {
        _ = AddTiered("small", AllLists(), evalTier: "  small\t");

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void EvaluatedTierDifferingOnlyInCase_IsAFinding()
    {
        _ = AddTiered("small", AllLists(), evalTier: "Small");

        Assert.Equal([EvalDifference("Sy11aTestTier evaluated 'Small' but the build recorded 'small'")], TierListMessages());
    }

    [Fact]
    public void ProjectThatIsATestProjectOnlyAtEvaluationTime_IsStillChecked()
    {
        // Recorded: no flag and no tier. Evaluated: IsTestProject true. Without the evaluation-time value the project would be skipped.
        _ = AddTiered(tier: null, AllLists(), testFlag: string.Empty, evalIsTestProject: "true");

        Assert.Equal(
            [InvalidTier(string.Empty), EvalDifference("IsTestProject evaluated 'true' but the build recorded ''")],
            TierListMessages());
    }

    [Fact]
    public void ProjectThatHasATierOnlyAtEvaluationTime_IsStillChecked()
    {
        _ = AddTiered(tier: null, [PackageFile(TestProjectsList)], testFlag: string.Empty, evalTier: "small");

        Assert.Equal(
            [InvalidTier(string.Empty, role: "test support"), EvalDifference("Sy11aTestTier evaluated 'small' but the build recorded ''")],
            TierListMessages());
    }

    [Fact]
    public void ProjectWithNoTierInputsAtEitherTime_IsNotChecked()
    {
        _ = AddTiered(tier: null, [PackageFile(ProductionList)], testFlag: string.Empty);

        Assert.Empty(_repo.Build().Findings);
    }

    [Theory]
    [InlineData("IsTestProject")]
    [InlineData("IsTestingPlatformApplication")]
    public void TestProject_LackingTheTestProjectsList_IsAFinding(string testFlag)
    {
        _ = AddTiered("large", [], testFlag);

        Assert.Equal([TestProjectsMissing()], TierListMessages());
    }

    [Fact]
    public void TestSupport_LackingTheTestProjectsList_IsAFindingForThatListOnly()
    {
        _ = AddTiered("small", [PackageFile(MediumList), PackageFile(SmallList)], testFlag: string.Empty);

        Assert.Equal([TestProjectsMissing()], TierListMessages());
    }

    [Fact]
    public void TestProject_WithAnAlteredTestProjectsList_IsAFinding()
    {
        File.AppendAllText(PackageFile(TestProjectsList), Environment.NewLine + "T:System.String;weakened" + Environment.NewLine);
        _ = AddTiered("large", [PackageFile(TestProjectsList)]);

        Assert.Equal([TestProjectsMissing()], TierListMessages());
    }

    [Fact]
    public void TierListFindings_AreCheckedPerProject()
    {
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList), PackageFile(SmallList)], name: "Good");
        _ = AddTiered("small", [PackageFile(TestProjectsList), PackageFile(MediumList)], name: "Bad");

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(["Bad"], finding.Projects);
        Assert.Equal("src/Bad/Bad.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void UnderSelfPolicy_TheInTreeListsAreAccepted()
    {
        string inTree = _repo.FullPath("src/Sy11a.Analyzers/buildTransitive");
        TestRepo.InstallPackageFiles(inTree);
        _repo.SelfPolicy = true;
        _ = AddTiered(
            "small",
            [Path.Combine(inTree, TestProjectsList), Path.Combine(inTree, MediumList), Path.Combine(inTree, SmallList)],
            packageDir: inTree);

        Assert.Empty(TierListMessages());
    }

    [Fact]
    public void WithoutSelfPolicy_TheInTreeListsAreRefused()
    {
        string inTree = _repo.FullPath("src/Sy11a.Analyzers/buildTransitive");
        TestRepo.InstallPackageFiles(inTree);
        _ = AddTiered(
            "small",
            [Path.Combine(inTree, TestProjectsList), Path.Combine(inTree, MediumList), Path.Combine(inTree, SmallList)],
            packageDir: inTree);

        Assert.Equal(3, TierListMessages().Length);
    }

    [Fact]
    public void UnderSelfPolicy_AnAlteredInTreeList_IsStillAFinding()
    {
        string inTree = _repo.FullPath("src/Sy11a.Analyzers/buildTransitive");
        TestRepo.InstallPackageFiles(inTree);
        File.AppendAllText(Path.Combine(inTree, SmallList), "// weakened" + Environment.NewLine);
        _repo.SelfPolicy = true;
        _ = AddTiered(
            "small",
            [Path.Combine(inTree, TestProjectsList), Path.Combine(inTree, MediumList), Path.Combine(inTree, SmallList)],
            packageDir: inTree);

        Assert.Equal([TierMissing("small", SmallList)], TierListMessages());
    }

    // ---- trust of Sy11a.Analyzers.TestGate.dll ----

    private string TestGateAt(string relativeToPackagesRoot) => Path.Combine(_repo.PackagesRoot, relativeToPackagesRoot);

    private static string ExpectedRefusal(string project = "App") => $"{TestGateDll} is not loaded from a trusted path for {project}";

    // The SY-NOPOLICY messages of an app that loads every healthy analyzer except its TestGate dll, which it loads from `path`.
    private string[] NoPolicyMessagesWithTestGateFrom(string? path)
    {
        List<string> analyzers = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith(TestGateDll, StringComparison.Ordinal))];
        if (path is not null)
        {
            analyzers.Add(path);
        }

        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj"), Analyzers = analyzers });
        return [.. _repo.Build().Findings.Where(f => f.RuleId is "SY-NOPOLICY").Select(f => f.Message)];
    }

    [Fact]
    public void TestGateDll_AtTheTrustedPackageLocation_IsAccepted()
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj") });

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void TestGateDll_NotLoadedAtAll_IsReportedLikeAMissingRequiredPolicyDll() =>
        Assert.Equal([ExpectedRefusal()], NoPolicyMessagesWithTestGateFrom(path: null));

    [Theory]
    [InlineData("sy11a.analyzers/0.0.1/analyzers/dotnet/cs/Sy11a.Analyzers.TestGate.dll")]
    [InlineData("sy11a.analyzers/PACKAGE_VERSION/analyzers/dotnet/cs/sub/Sy11a.Analyzers.TestGate.dll")]
    [InlineData("sy11a.analyzers/PACKAGE_VERSION/analyzers/dotnet/roslyn4.7/cs/Sy11a.Analyzers.TestGate.dll")]
    [InlineData("sy11a.analyzers/PACKAGE_VERSION/analyzers/dotnet/vb/Sy11a.Analyzers.TestGate.dll")]
    [InlineData("sy11a.analyzers/PACKAGE_VERSION/analyzers/dotnet/cs/Other.dll")]
    [InlineData("sy11a.analyzers/PACKAGE_VERSION/Sy11a.Analyzers.TestGate.dll")]
    [InlineData("evil.package/PACKAGE_VERSION/analyzers/dotnet/cs/Sy11a.Analyzers.TestGate.dll")]
    public void TestGateDll_FromAnotherFolderOfThePackagesRoot_IsRefused(string relative)
    {
        string path = TestGateAt(relative.Replace("PACKAGE_VERSION", AuditedSdk.PackageVersion, StringComparison.Ordinal));

        Assert.Equal([ExpectedRefusal()], NoPolicyMessagesWithTestGateFrom(path));
    }

    [Fact]
    public void TestGateDll_FromTheRepository_IsRefused() =>
        Assert.Equal([ExpectedRefusal()], NoPolicyMessagesWithTestGateFrom(_repo.FullPath("tools/" + TestGateDll)));

    [Fact]
    public void TestGateDll_FromTheOutsideFolder_IsRefused() =>
        Assert.Equal([ExpectedRefusal()], NoPolicyMessagesWithTestGateFrom(_repo.OutsidePath(TestGateDll)));

    [Fact]
    public void TheSuppressorsDllInPlaceOfTheTestGateDll_DoesNotCount()
    {
        string suppressors = _repo.HealthyAnalyzers().Single(a => a.EndsWith("Sy11a.Analyzers.Suppressors.dll", StringComparison.Ordinal));

        Assert.Equal([ExpectedRefusal()], NoPolicyMessagesWithTestGateFrom(suppressors));
    }

    public static TheoryData<bool, string, bool, bool> InTreeTestGateCases()
    {
        const string dir = "src/Sy11a.Analyzers.TestGate";
        return new()
        {
            { true, dir + "/bin/Debug/netstandard2.0/" + TestGateDll, false, false },
            { true, dir + "/obj/Debug/netstandard2.0/" + TestGateDll, false, false },
            { false, dir + "/bin/Debug/netstandard2.0/" + TestGateDll, false, true },
            { true, dir + "/bin/Debug/netstandard2.0/" + TestGateDll, true, true },
            { true, dir + "/bin/Debug/netstandard2.0/Other.dll", false, true },
            { true, dir + "/" + TestGateDll, false, true },
            { true, dir + "/bin/" + TestGateDll, false, true },
            { true, "src/Other/bin/Debug/netstandard2.0/" + TestGateDll, false, true },
            { true, "src/Sy11a.Analyzers.Suppressors/bin/Debug/netstandard2.0/" + TestGateDll, false, true },
        };
    }

    [Theory]
    [MemberData(nameof(InTreeTestGateCases))]
    public async Task TestGateDll_FromTheInTreeProject_PassesOnlyWithSelfPolicyAndAnUntrackedBuildOutputDllAsync(
        bool selfPolicy, string relative, bool tracked, bool refused)
    {
        string dll = _repo.WriteSource(relative, "x");
        if (tracked)
        {
            await _repo.TrackAsync(dll);
        }

        _repo.SelfPolicy = selfPolicy;

        string[] messages = NoPolicyMessagesWithTestGateFrom(dll);

        string[] expected = refused ? [ExpectedRefusal()] : [];
        Assert.Equal(expected, messages);
    }

    // ---- bypass findings on the SYT rules ----

    [Fact]
    public void PragmaDisableOfSyt0001_IsASuppressFinding()
    {
        string file = _repo.WriteSource("src/A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0", new Diag("SYT0001", "error", file, 3, 5, Suppressions: [DiagSuppression.Pragma]));

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-SUPPRESS", finding.RuleId);
        Assert.Equal("SYT0001 is suppressed by #pragma warning disable", finding.Message);
    }

    [Fact]
    public void NoWarnOfSyt0001_IsANoWarnFinding()
    {
        const string line = "    <NoWarn>$(NoWarn);SYT0001</NoWarn>";
        _ = _repo.WriteSource("Directory.Build.props", TestRepo.PropsWith(line));
        _ = _repo.AddScanned("App", "net10.0", p => p with { NoWarn = ["SYT0001"], ProjectPath = _repo.FullPath("src/App/App.csproj") });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-NOWARN", finding.RuleId);
        Assert.Equal("SYT0001 is listed in NoWarn", finding.Message);
        Assert.Equal("Directory.Build.props", finding.Path);
        Assert.Equal(3, finding.StartLine);
    }

    [Fact]
    public void SeverityLineLoweringSyt0001_IsASeverityFinding()
    {
        string file = _repo.WriteSource(".editorconfig", "root = true", "[*.cs]", "dotnet_diagnostic.SYT0001.severity = none");
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, file] });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-SEVERITY", finding.RuleId);
        Assert.Equal("dotnet_diagnostic.SYT0001.severity = none lowers gated rule SYT0001", finding.Message);
        Assert.Equal(".editorconfig:3:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void EmbeddedCatalog_GatesTheTestGateRules()
    {
        Assert.True(EmbeddedRuleCatalog.Value.IsGated("SYT0001"));
        Assert.True(EmbeddedRuleCatalog.Value.IsGated("SYT0002"));
    }

    // ---- the report ----

    [Fact]
    public void Syt0001WithoutALocation_IsShownAtTheProjectAndRendersInMarkdown()
    {
        string file = _repo.WriteSource("src/App/A.cs", "class A { }");
        _ = _repo.AddWith(
            "Tests", "net10.0",
            p => p with { ProjectPath = _repo.FullPath("src/Tests/Tests.csproj") },
            new Diag("SYT0001", "error", file, Message: "declares no valid Sy11aTestTier", NoLocation: true));

        CheckReport report = _repo.Build();
        string markdown = MarkdownReport.Render(report, _repo.Root);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SYT0001", finding.RuleId);
        Assert.Equal(["Tests"], finding.Projects);
        string[] lines = markdown.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Contains("## `SYT0001`: Title of SYT0001", lines, StringComparer.Ordinal);
        Assert.Contains("- `Tests` (project): declares no valid Sy11aTestTier", lines, StringComparer.Ordinal);
        Assert.DoesNotContain(lines, l => l.StartsWith("- :", StringComparison.Ordinal));
    }
}
