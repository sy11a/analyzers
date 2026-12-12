using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// SY-LAYOUT (DF-001): a test project lives under <c>tests/</c> below the layout root, a production project outside it,
/// unless every project that references it lives under <c>tests/</c> (a test-support library).
/// </summary>
public sealed class LayoutLintTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public LayoutLintTests() => _repo.LayoutRoot = _repo.Root;

    public void Dispose() => _repo.Dispose();

    private static string TestOutside(string project) => $"{project} is a test project outside tests/; move it under tests/";

    private static string ProductionInside(string project) =>
        $"{project} is a production project under tests/; move it out of tests/ (only a library referenced by test projects alone may live there)";

    // A healthy project at <relativeDirectory>/<name>/<name>.csproj below the repository root, with the given recorded properties.
    private CompiledProject AddAt(string relativeDirectory, string name, params (string Name, string Value)[] properties) =>
        AddFile(_repo.FullPath($"{relativeDirectory}/{name}/{name}.csproj"), name, "net10.0", properties);

    private CompiledProject AddFile(string projectPath, string name, string tfm, params (string Name, string Value)[] properties)
    {
        return _repo.AddScanned(name, tfm, p =>
        {
            Dictionary<string, string> recorded = new(p.Properties, StringComparer.OrdinalIgnoreCase);
            foreach ((string property, string value) in properties)
            {
                recorded[property] = value;
            }

            return p with { ProjectPath = projectPath, Properties = recorded };
        });
    }

    private static readonly (string Name, string Value) _testFlag = ("IsTestProject", "true");

    private static string Key(CompiledProject project) => PathHelper.NormalizeAbsolute(project.ProjectPath!);

    private void Dependents(params (CompiledProject Referenced, CompiledProject[] By)[] edges)
    {
        _repo.ProjectDependents = edges.ToDictionary(
            e => Key(e.Referenced),
            e => (IReadOnlyList<string>)[.. e.By.Select(p => Key(p))],
            StringComparer.Ordinal);
    }

    private Finding[] LayoutFindings() => [.. _repo.Build().Findings.Where(f => f.RuleId is "SY-LAYOUT")];

    private string[] LayoutMessages() => [.. LayoutFindings().Select(f => f.Message).Order(StringComparer.Ordinal)];

    // ---- test projects ----

    [Fact]
    public void TestProjectUnderTests_IsClean()
    {
        _ = AddAt("tests", "App.Tests", _testFlag);

        Assert.Empty(LayoutFindings());
    }

    // tests/a and tests/b link to each other: a project spelled below either cannot be placed, so it is a finding, whichever
    // side of the rule would have passed it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProjectSpelledThroughALinkCycleUnderTests_IsAFindingBecauseItsPlaceCannotBeResolved(bool testProject)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        _ = Directory.CreateDirectory(_repo.FullPath("tests"));
        _ = Directory.CreateSymbolicLink(_repo.FullPath("tests/a"), _repo.FullPath("tests/b"));
        _ = Directory.CreateSymbolicLink(_repo.FullPath("tests/b"), _repo.FullPath("tests/a"));

        _ = testProject ? AddAt("tests/a", "App.Tests", _testFlag) : AddAt("tests/a", "App");

        Assert.Equal([testProject ? TestOutside("App.Tests") : ProductionInside("App")], LayoutMessages());
    }

    [Fact]
    public void TestProjectNestedDeeperUnderTests_IsClean()
    {
        _ = AddAt("tests/unit", "App.Tests", _testFlag);

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void TestProjectInSrc_IsAFindingAtTheProjectFile()
    {
        _ = AddAt("src", "App.Tests", _testFlag);

        Finding finding = Assert.Single(LayoutFindings());

        Assert.Equal(TestOutside("App.Tests"), finding.Message);
        Assert.Equal("src/App.Tests/App.Tests.csproj", finding.Path);
        Assert.Equal((1, 1), (finding.StartLine, finding.StartColumn));
        Assert.Equal("error", finding.Level);
        Assert.Equal(["App.Tests"], finding.Projects);
    }

    [Fact]
    public void TestProjectAtTheLayoutRootItself_IsAFinding()
    {
        _ = AddFile(_repo.FullPath("App.Tests.csproj"), "App.Tests", "net10.0", _testFlag);

        Assert.Equal([TestOutside("App.Tests")], LayoutMessages());
    }

    [Fact]
    public void TestsAsALaterSegment_IsNotUnderTests()
    {
        _ = AddAt("src/tests", "App.Tests", _testFlag);

        Assert.Equal([TestOutside("App.Tests")], LayoutMessages());
    }

    [Fact]
    public void TestProjectOutsideTheLayoutRoot_IsAFinding()
    {
        _ = AddFile(_repo.OutsidePath("Far/Far.csproj"), "Far", "net10.0", _testFlag);

        Assert.Equal([TestOutside("Far")], LayoutMessages());
    }

    [Fact]
    public void CapitalizedTestsFolder_IsNotTests()
    {
        // The rule names one folder and compares ordinally: Tests/ is not tests/.
        _ = AddAt("Tests", "App.Tests", _testFlag);

        Assert.Equal([TestOutside("App.Tests")], LayoutMessages());
    }

    [Theory]
    [InlineData("IsTestProject", "true")]
    [InlineData("IsTestProject", "True")]
    [InlineData("IsTestingPlatformApplication", "true")]
    [InlineData("Sy11aEvalIsTestProject", "true")]
    [InlineData("Sy11aEvalIsTestingPlatformApplication", "true")]
    [InlineData("Sy11aTestTier", "small")]
    [InlineData("Sy11aTestTier", "large")]
    [InlineData("Sy11aTestTier", "not-a-tier")]
    public void EachTestMarker_MakesTheProjectATestProject(string property, string value)
    {
        _ = AddAt("src", "Marked", (property, value));

        Assert.Equal([TestOutside("Marked")], LayoutMessages());
    }

    [Fact]
    public void TierOnlyProjectUnderTests_IsCleanEvenWithoutDependents()
    {
        // A Sy11aTestTier alone counts as a test project, so the support-library exception is never consulted.
        _ = AddAt("tests", "Lib.SmallTests", ("Sy11aTestTier", "small"));

        Assert.Empty(LayoutFindings());
    }

    [Theory]
    [InlineData("IsTestProject", "false")]
    [InlineData("Sy11aTestTier", "")]
    [InlineData("Sy11aTestTier", "   ")]
    public void FlagOffOrBlankTier_IsProduction(string property, string value)
    {
        _ = AddAt("src", "App", (property, value));
        _ = AddAt("tests", "Stray", (property, value));

        Assert.Equal([ProductionInside("Stray")], LayoutMessages());
    }

    // Opus review minor 9 of 92985711: the project name is consumer-controlled; a backtick, a line break and a bidi
    // override in it are written out once (not escaped twice), so the name cannot end the line or open a code span.
    // 92985711 quoted the name raw.
    private const string HostileName = "App`\n\u202EX";
    private const string HostileNameShown = "App\\u0060\\u000A\\u202EX";

    [Fact]
    public void ATestProjectOutsideTestsWithAHostileName_IsNamedNeutralised()
    {
        _ = AddFile(_repo.FullPath("src/App/App.csproj"), HostileName, "net10.0", _testFlag);

        Assert.Equal([TestOutside(HostileNameShown)], LayoutMessages());
    }

    [Fact]
    public void AProductionProjectUnderTestsWithAHostileName_IsNamedNeutralised()
    {
        _ = AddFile(_repo.FullPath("tests/Stray/Stray.csproj"), HostileName, "net10.0");

        Assert.Equal([ProductionInside(HostileNameShown)], LayoutMessages());
    }

    // ---- production projects ----

    [Fact]
    public void ProductionProjectInSrc_IsClean()
    {
        _ = AddAt("src", "App");

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void ProductionProjectOutsideTheLayoutRoot_IsClean()
    {
        _ = AddFile(_repo.OutsidePath("Far/Far.csproj"), "Far", "net10.0");

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void ProductionProjectUnderTests_IsAFindingAtTheProjectFile()
    {
        _ = AddAt("tests", "Helpers");

        Finding finding = Assert.Single(LayoutFindings());

        Assert.Equal(ProductionInside("Helpers"), finding.Message);
        Assert.Equal("tests/Helpers/Helpers.csproj", finding.Path);
        Assert.Equal((1, 1), (finding.StartLine, finding.StartColumn));
    }

    [Fact]
    public void SupportLibraryReferencedOnlyByTestsProjects_IsClean()
    {
        CompiledProject support = AddAt("tests", "Support");
        CompiledProject unit = AddAt("tests", "App.UnitTests", _testFlag);
        CompiledProject e2e = AddAt("tests/e2e", "App.EndToEndTests", _testFlag);
        Dependents((support, [unit, e2e]));

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void SupportLibraryReferencedByAnotherSupportLibraryUnderTests_IsClean()
    {
        // Every direct dependent is under tests/; whether a dependent is itself a test project is not asked.
        CompiledProject inner = AddAt("tests", "Inner");
        CompiledProject outer = AddAt("tests", "Outer");
        CompiledProject unit = AddAt("tests", "App.UnitTests", _testFlag);
        Dependents((inner, [outer]), (outer, [unit]));

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void SupportLibraryAlsoReferencedFromSrc_IsAFinding()
    {
        CompiledProject support = AddAt("tests", "Support");
        CompiledProject unit = AddAt("tests", "App.UnitTests", _testFlag);
        CompiledProject app = AddAt("src", "App");
        Dependents((support, [app, unit]));

        Assert.Equal([ProductionInside("Support")], LayoutMessages());
    }

    [Fact]
    public void SupportLibraryReferencedFromOutsideTheLayoutRoot_IsAFinding()
    {
        CompiledProject support = AddAt("tests", "Support");
        CompiledProject far = AddFile(_repo.OutsidePath("Far/Far.csproj"), "Far", "net10.0", _testFlag);
        Dependents((support, [far]));

        Assert.Equal([TestOutside("Far"), ProductionInside("Support")], LayoutMessages());
    }

    [Fact]
    public void SupportLibraryWithAnEmptyDependentList_IsAFinding()
    {
        CompiledProject support = AddAt("tests", "Support");
        _repo.ProjectDependents = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [Key(support)] = [] };

        Assert.Equal([ProductionInside("Support")], LayoutMessages());
    }

    [Fact]
    public void UnreferencedLibraryUnderTests_IsAFinding()
    {
        CompiledProject support = AddAt("tests", "Support");
        _ = AddAt("tests", "Orphan");
        CompiledProject unit = AddAt("tests", "App.UnitTests", _testFlag);
        Dependents((support, [unit]));

        Assert.Equal([ProductionInside("Orphan")], LayoutMessages());
    }

    [Fact]
    public void LibraryUnderTestsWithoutAnyDependentsMap_IsAFinding()
    {
        // No dependents from the caller: the exception cannot be proven, so the production project under tests/ is reported.
        _ = AddAt("tests", "Support");

        Assert.Equal([ProductionInside("Support")], LayoutMessages());
    }

    [Fact]
    public void LibraryUnderCapitalizedTests_IsNotUnderTests()
    {
        _ = AddAt("Tests", "Support");

        Assert.Empty(LayoutFindings());
    }

    // ---- one finding per project file; nothing to measure ----

    [Fact]
    public void MultiTargetedTestProject_IsReportedOnce()
    {
        string path = _repo.FullPath("src/App.Tests/App.Tests.csproj");
        _ = AddFile(path, "App.Tests", "net10.0", _testFlag);
        _ = AddFile(path, "App.Tests", "net9.0", _testFlag);

        Finding finding = Assert.Single(LayoutFindings());

        Assert.Equal(TestOutside("App.Tests"), finding.Message);
        Assert.Equal(["App.Tests"], finding.Projects);
    }

    [Fact]
    public void MultiTargetedProductionProjectUnderTests_IsReportedOnce()
    {
        string path = _repo.FullPath("tests/Helpers/Helpers.csproj");
        _ = AddFile(path, "Helpers", "net10.0");
        _ = AddFile(path, "Helpers", "net9.0");

        _ = Assert.Single(LayoutFindings());
    }

    [Fact]
    public void SeveralMisplacedProjects_AreReportedOneEach()
    {
        _ = AddAt("src", "A.Tests", _testFlag);
        _ = AddAt("src", "B.Tests", ("Sy11aTestTier", "medium"));
        _ = AddAt("tests", "Helpers");
        _ = AddAt("src", "App");
        _ = AddAt("tests", "App.Tests", _testFlag);

        Assert.Equal([TestOutside("A.Tests"), TestOutside("B.Tests"), ProductionInside("Helpers")], LayoutMessages());
    }

    [Fact]
    public void NoLayoutRoot_ReportsNothing()
    {
        _repo.LayoutRoot = null;
        _ = AddAt("src", "App.Tests", _testFlag);
        _ = AddAt("tests", "Helpers");

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void ProjectWithoutAProjectPath_ReportsNothing()
    {
        _ = _repo.AddScanned("App.Tests", "net10.0", p => p with
        {
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase) { ["IsTestProject"] = "true" },
        });

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void LayoutRootBelowTheRepositoryRoot_IsWhereTheSplitIsMeasuredFrom()
    {
        // The solution sits in sub/, so sub/tests/ is the tests folder and the repository's own tests/ is not.
        _repo.LayoutRoot = _repo.FullPath("sub");
        _ = AddAt("sub/tests", "Good.Tests", _testFlag);
        _ = AddAt("tests", "Bad.Tests", _testFlag);

        Finding finding = Assert.Single(LayoutFindings());

        Assert.Equal(TestOutside("Bad.Tests"), finding.Message);
        Assert.Equal("tests/Bad.Tests/Bad.Tests.csproj", finding.Path);
    }

    [Fact]
    public void LayoutRootWithATrailingSeparator_MeasuresTheSame()
    {
        _repo.LayoutRoot = _repo.Root + "/";
        _ = AddAt("tests", "Good.Tests", _testFlag);
        _ = AddAt("src", "Bad.Tests", _testFlag);

        Assert.Equal([TestOutside("Bad.Tests")], LayoutMessages());
    }

    // ---- symlinks ----

    // A symlink to the repository root, kept outside it.
    private string LinkToRoot()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symlink needs a privilege on Windows.");
        string link = Path.Combine(_repo.Outside, "root-link");
        _ = Directory.CreateSymbolicLink(link, _repo.Root);
        return link;
    }

    [Fact]
    public void LayoutRootReachedThroughASymlink_StillRecognisesATestProjectUnderTests()
    {
        _repo.LayoutRoot = LinkToRoot();
        _ = AddAt("tests", "App.Tests", _testFlag);

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void LayoutRootReachedThroughASymlink_StillFlagsATestProjectInSrc()
    {
        _repo.LayoutRoot = LinkToRoot();
        _ = AddAt("src", "App.Tests", _testFlag);

        Assert.Equal([TestOutside("App.Tests")], LayoutMessages());
    }

    [Fact]
    public void LayoutRootReachedThroughASymlink_StillFlagsAProductionProjectUnderTests()
    {
        _repo.LayoutRoot = LinkToRoot();
        _ = AddAt("tests", "Helpers");
        _ = AddAt("src", "App");

        Assert.Equal([ProductionInside("Helpers")], LayoutMessages());
    }

    [Fact]
    public void ProjectPathReachedThroughASymlink_StillRecognisesATestProjectUnderTests()
    {
        string link = LinkToRoot();
        _ = AddFile(Path.Combine(link, "tests/App.Tests/App.Tests.csproj"), "App.Tests", "net10.0", _testFlag);

        Assert.Empty(LayoutFindings());
    }

    [Fact]
    public void ProjectPathReachedThroughASymlink_StillFlagsATestProjectInSrc()
    {
        string link = LinkToRoot();
        _ = AddFile(Path.Combine(link, "src/App.Tests/App.Tests.csproj"), "App.Tests", "net10.0", _testFlag);

        Assert.Equal([TestOutside("App.Tests")], LayoutMessages());
    }

    [Fact]
    public void ProjectPathReachedThroughASymlink_StillFlagsAProductionProjectUnderTests()
    {
        string link = LinkToRoot();
        _ = AddFile(Path.Combine(link, "tests/Helpers/Helpers.csproj"), "Helpers", "net10.0");

        Assert.Equal([ProductionInside("Helpers")], LayoutMessages());
    }

    [Fact]
    public void SymlinkInsideTheRepositoryPointingIntoTests_ResolvesToTheTarget()
    {
        // src/linked -> tests/real: a test project reached through src/linked is under tests/ on disk.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symlink needs a privilege on Windows.");
        _ = Directory.CreateDirectory(_repo.FullPath("tests/real"));
        _ = Directory.CreateDirectory(_repo.FullPath("src"));
        _ = Directory.CreateSymbolicLink(_repo.FullPath("src/linked"), _repo.FullPath("tests/real"));
        _ = AddFile(_repo.FullPath("src/linked/App.Tests.csproj"), "App.Tests", "net10.0", _testFlag);

        Assert.Empty(LayoutFindings());
    }
}
