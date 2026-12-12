using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Sy11a.Lint.EndToEndTests.CheckRepo;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The gate's handling of the build itself: the tier inputs it requires from the build, and builds it cannot check.
/// </summary>
public sealed partial class CheckBuildEndToEndTests : IDisposable
{
    private readonly CheckRepo _repo;

    public CheckBuildEndToEndTests(PackedPolicy policy) => _repo = new CheckRepo(policy);

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task BrokenGitDirectory_CannotCheckWithAGitProblemAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _ = Directory.CreateDirectory(Path.Combine(_repo.Root, "Clean", ".git"));

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        Assert.Contains(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-GIT");
        Assert.False((bool?)Invocation(run.Sarif)["executionSuccessful"]);
    }

    [Fact]
    public async Task ThrowingAnalyzer_CannotCheckAndRetriesOnceAsync()
    {
        _repo.CopyFixture("ThrowingAnalyzer", "ThrowingAnalyzer");
        _repo.RemovePolicy();
        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync(Path.Combine("ThrowingAnalyzer", "Consumer", "Consumer.csproj"));

        run.AssertExit(2);
        Assert.True(Notifications(run.Sarif).Any(n => (string?)n["descriptor"]!["id"] is "AD0001"), run.Describe());
        Assert.False((bool?)Invocation(run.Sarif)["executionSuccessful"]);
        Assert.Contains("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoreFailure_CannotCheckAndRetriesOnceAsync()
    {
        _repo.CopyFixture("RestoreFailure", "RestoreFailure");
        ToolRun run = await _repo.CheckCopiedAsync("RestoreFailure");

        run.AssertExit(2);
        Assert.Contains(
            Notifications(run.Sarif),
            n => (string?)n["descriptor"]!["id"] is "SY-BUILD"
                && RestoreErrorCode.IsMatch((string?)n["message"]!["text"] ?? string.Empty));
        Assert.Contains("retrying restore after exit", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectThatNeverReachesTheCompiler_IsNotBuiltOnTheFirstBuildAndAfterTheRetryAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Directory.Build.targets", NoCompileTargets);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        JsonNode problem = Assert.Single(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-NOTBUILT");
        Assert.Contains("Clean", (string?)problem["message"]!["text"], StringComparison.Ordinal);
        Assert.Contains("retrying after", run.Stderr, StringComparison.Ordinal);
        string[] builds = await File.ReadAllLinesAsync(Path.Combine(_repo.Root, "Clean", "builds.txt"), TestContext.Current.CancellationToken);
        Assert.Equal(2, builds.Length);
    }

    [Fact]
    public async Task ProjectReferenceThatNeverReachesTheCompiler_IsNotBuiltWhenTargetingTheProjectFileAsync()
    {
        _repo.CopyFixture("Affected", "Affected");
        _repo.WriteFile("Affected/Lib/Directory.Build.targets", NoCompileTargets);
        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync(Path.Combine("Affected", "App", "App.csproj"));

        run.AssertExit(2);
        // Lib's empty CoreCompile leaves no obj/Lib.dll to copy, so App's build fails on it and App never compiles either.
        string[] notBuilt =
        [
            .. Notifications(run.Sarif)
                .Where(n => (string?)n["descriptor"]!["id"] is "SY-NOTBUILT")
                .Select(n => (string?)n["message"]!["text"] ?? string.Empty)
                .Order(StringComparer.Ordinal),
        ];
        Assert.True(notBuilt.SequenceEqual(["App is in the solution but did not compile", "Lib is in the solution but did not compile"]), string.Join('\n', notBuilt) + "\n" + run.Describe());
    }

    [Fact]
    public async Task DirectoryWithTwoProjectFiles_IsAGraphToolProblemAndNothingIsBuiltAsync()
    {
        _repo.CopyFixture("Clean", "Several");
        File.Copy(Path.Combine(_repo.Root, "Several", "Clean.csproj"), Path.Combine(_repo.Root, "Several", "Second.csproj"));

        ToolRun run = await _repo.CheckCopiedAsync("Several");

        AssertGraphProblem(run, "several");
        Assert.False(Directory.Exists(Path.Combine(_repo.Root, "Several", "obj")));
    }

    [Fact]
    public async Task DirectoryWithASolutionAndAProject_IsAGraphToolProblemAsync()
    {
        _repo.CopyFixture("Clean", "Mixed");
        _repo.WriteFile("Mixed/Mixed.slnx", """<Solution><Project Path="Clean.csproj" /></Solution>""");

        ToolRun run = await _repo.CheckCopiedAsync("Mixed");

        AssertGraphProblem(run, "several");
    }

    [Fact]
    public async Task DirectoryWithoutAProjectOrSolution_IsAGraphToolProblemAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(_repo.Root, "Empty"));

        ToolRun run = await _repo.CheckCopiedAsync("Empty");

        AssertGraphProblem(run, "no / several");
    }

    [Fact]
    public async Task ProjectFileThatCannotBeRead_IsAGraphToolProblemAfterARetryAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(_repo.Root, "Broken"));
        _repo.WriteFile("Broken/Broken.csproj", "this is not a project file");

        ToolRun run = await _repo.CheckCopiedAsync(Path.Combine("Broken", "Broken.csproj"));

        AssertGraphProblem(run, "dotnet msbuild failed");
        Assert.Contains("retrying after: SY-GRAPH", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SolutionResolvedWithoutAnyCSharpProject_IsAGraphToolProblemNotACleanRunAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(_repo.Root, "Fs"));
        _repo.WriteFile("Fs/Fs.fsproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");

        ToolRun run = await _repo.CheckCopiedAsync(Path.Combine("Fs", "Fs.fsproj"));

        AssertGraphProblem(run, "lists no C# projects");
    }

    [Fact]
    public async Task CodelessBuildError_IsABuildProblemAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.InsertIntoProject("Clean/Clean.csproj", """<Target Name="Fail" BeforeTargets="CoreCompile"><Error Text="codeless failure" /></Target>""");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        JsonNode problem = Assert.Single(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-BUILD");
        Assert.Contains("codeless failure", (string?)problem["message"]!["text"], StringComparison.Ordinal);
    }

    // #482: the skipped-import parser knows "Could not resolve SDK" and records no path for it, so an unresolvable SDK must still
    // stop the check by itself: the project graph cannot even be evaluated (SY-GRAPH, exit 2), no build runs, nothing is clean.
    [Fact]
    public async Task ProjectWithAnSdkThatCannotBeResolved_CannotCheckAndNamesTheSdkAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.WriteFile("Clean/Clean.csproj", """
            <Project Sdk="Does.Not.Exist/1.0.0">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        Assert.Contains(
            Notifications(run.Sarif),
            n => (string?)n["descriptor"]!["id"] is "SY-GRAPH" && ((string?)n["message"]!["text"])!.Contains("MSB4236", StringComparison.Ordinal)
                && ((string?)n["message"]!["text"])!.Contains("Does.Not.Exist", StringComparison.Ordinal));
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-SANDBOX");
        Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
    }

    [Fact]
    public async Task BuildErrorWithACodeThatIsNotALetterThenDigitsShape_IsABuildProblemAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.InsertIntoProject("Clean/Clean.csproj", """<Target Name="Fail" BeforeTargets="CoreCompile"><Error Code="X-1" Text="odd code" /></Target>""");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        JsonNode problem = Assert.Single(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-BUILD");
        Assert.Contains("X-1", (string?)problem["message"]!["text"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConsumerOnAnotherSdkBand_FailsTheBuildWithThePackagesSdkErrorAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        _repo.InsertIntoProject("Clean/Clean.csproj", "<PropertyGroup><Sy11aAuditedSdkVersion>9.0.100</Sy11aAuditedSdkVersion></PropertyGroup>");

        ToolRun run = await _repo.CheckCopiedAsync("Clean");

        run.AssertExit(2);
        Assert.Contains(
            Notifications(run.Sarif),
            n => (string?)n["descriptor"]!["id"] is "SY-BUILD" && ((string?)n["message"]!["text"])!.Contains("SY-SDK", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PackagesRootInsideTheRepository_CannotCheckAndDoesNotRetryAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["NUGET_PACKAGES"] = Path.Combine(_repo.Root, "Clean", "packages"),
        };

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        run.AssertExit(2);
        JsonNode problem = Assert.Single(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-TRUST");
        Assert.Contains("inside the repository", (string?)problem["message"]!["text"], StringComparison.Ordinal);
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_repo.Root, "Clean", "obj")));
    }

    [Fact]
    public async Task PackagesRootWithADotDotSegment_CannotCheckAsync()
    {
        _repo.CopyFixture("Clean", "Clean");
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["NUGET_PACKAGES"] = _repo.Policy.PackagesDirectory + "/../packages",
        };

        ToolRun run = await _repo.CheckCopiedAsync("Clean", environment);

        run.AssertExit(2);
        Assert.Contains(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-TRUST");
        Assert.DoesNotContain("retrying after", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SmallTierProject_ThatGetsItsLists_IsCleanAsync()
    {
        CopyCleanUnderTests();
        _repo.InsertIntoProject(TestProject, "<PropertyGroup><Sy11aTestTier>small</Sy11aTestTier></PropertyGroup>");

        ToolRun run = await CheckTestProjectAsync();

        run.AssertExit(0);
        Assert.Empty(SyRuleIds(run));
    }

    [Fact]
    public async Task ConsumerTargetAfterBeforeCompileThatRemovesTheSmallList_IsSeenAsTierListFindingAsync()
    {
        // The logger records Csc's own AdditionalFiles input, so a removal after BeforeCompile is seen.
        CopyCleanUnderTests();
        _repo.InsertIntoProject(
            TestProject,
            """
            <PropertyGroup><Sy11aTestTier>small</Sy11aTestTier></PropertyGroup>
            <Target Name="StripTierSmall" AfterTargets="BeforeCompile">
              <ItemGroup>
                <AdditionalFiles Remove="$(Sy11aAnalyzersPackageDir)BannedSymbols.Sy11a.TierSmall.txt" />
              </ItemGroup>
            </Target>
            """);

        ToolRun run = await CheckTestProjectAsync();

        run.AssertExit(1);
        AssertSingleAt(run, "SY-TIERLIST", TestProject, 1, "the small test tier requires BannedSymbols.Sy11a.TierSmall.txt; it is missing, moved or altered for Clean");
        Assert.Equal(["SY-TIERLIST"], SyRuleIds(run));
    }

    [Fact]
    public async Task ConsumerRemovingShapeCompilerVisibleProperties_IsSeenAsTierListFindingsAsync()
    {
        // The shape facts of SYT0003 to SYT0006 are protected like the tier inputs: the removed entries are named, and the
        // generated editorconfig that therefore lacks their keys is a second finding.
        CopyCleanUnderTests();
        _repo.InsertIntoProject(
            TestProject,
            """
            <PropertyGroup><Sy11aTestTier>small</Sy11aTestTier></PropertyGroup>
            <ItemGroup>
              <CompilerVisibleProperty Remove="Sy11aShapeComputed" />
              <CompilerVisibleProperty Remove="Sy11aShapeXunit3Version" />
              <CompilerVisibleProperty Remove="Sy11aShapeHasCoverletMtp" />
            </ItemGroup>
            """);

        ToolRun run = await CheckTestProjectAsync();

        run.AssertExit(1);
        AssertSingleAt(run, "SY-TIERLIST", TestProject, 1, "the analyzers' tier inputs require the CompilerVisibleProperty entries Sy11aShapeComputed, Sy11aShapeXunit3Version, Sy11aShapeHasCoverletMtp; they are missing for Clean");
        string[] texts = TierListTexts(run);
        string mismatch = Assert.Single(texts, t => t.Contains("disagrees with the recorded tier inputs", StringComparison.Ordinal));
        Assert.EndsWith(".GeneratedMSBuildEditorConfig.editorconfig disagrees with the recorded tier inputs for Clean: build_property.Sy11aShapeComputed, build_property.Sy11aShapeXunit3Version, build_property.Sy11aShapeHasCoverletMtp", mismatch, StringComparison.Ordinal);
        Assert.Equal(2, texts.Length);
    }

    [Fact]
    public async Task ConsumerRemovingACompilerVisibleProperty_IsSeenAsTierListFindingAsync()
    {
        // The csproj body comes after the package props, so the Remove takes effect and the analyzers would lose their input.
        CopyCleanUnderTests();
        _repo.InsertIntoProject(
            TestProject,
            """
            <PropertyGroup><Sy11aTestTier>small</Sy11aTestTier></PropertyGroup>
            <ItemGroup><CompilerVisibleProperty Remove="Sy11aTestTier" /></ItemGroup>
            """);

        ToolRun run = await CheckTestProjectAsync();

        run.AssertExit(1);
        // Two findings: the removed entry itself, and the generated editorconfig that therefore lacks the tier key.
        AssertSingleAt(run, "SY-TIERLIST", TestProject, 1, "the analyzers' tier inputs require the CompilerVisibleProperty entries Sy11aTestTier; they are missing for Clean");
        string[] texts = TierListTexts(run);
        string mismatch = Assert.Single(texts, t => t.Contains("disagrees with the recorded tier inputs", StringComparison.Ordinal));
        Assert.StartsWith("the generated editorconfig ", mismatch, StringComparison.Ordinal);
        Assert.EndsWith(".GeneratedMSBuildEditorConfig.editorconfig disagrees with the recorded tier inputs for Clean: build_property.Sy11aTestTier", mismatch, StringComparison.Ordinal);
        Assert.Equal(["SY-TIERLIST", "SY-TIERLIST"], SyRuleIds(run));
        Assert.Equal(2, texts.Length);
        Assert.DoesNotContain(texts, t => t.Contains("is_global", StringComparison.Ordinal) || t.Contains("does not write", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConsumerTurningTheEditorConfigGeneratorOff_IsSeenAsTierListAndBuildPropFindingsAsync()
    {
        // With the generator off the SDK writes no editorconfig, so the analyzers would read no tier input at all.
        CopyCleanUnderTests();
        _repo.InsertIntoProject(
            TestProject,
            """
            <PropertyGroup><Sy11aTestTier>small</Sy11aTestTier><GenerateMSBuildEditorConfigFile>false</GenerateMSBuildEditorConfigFile></PropertyGroup>
            """);

        ToolRun run = await CheckTestProjectAsync();

        run.AssertExit(1);
        Assert.Equal(["SY-BUILDPROP", "SY-TIERLIST", "SY-TIERLIST", "SY-TIERLIST"], SyRuleIds(run));
        string[] texts = TierListTexts(run);
        // The visible properties are read from the SDK's editorconfig task, which does not run with the generator off.
        _ = Assert.Single(texts, t => t.StartsWith("the analyzers' tier inputs require the CompilerVisibleProperty entries Sy11aTestTier,", StringComparison.Ordinal));
        Assert.Contains("the analyzers' tier inputs require the SDK-generated editorconfig; Clean records GenerateMSBuildEditorConfigFile 'false'", texts, StringComparer.Ordinal);
        string notListed = Assert.Single(texts, t => t.Contains("is not among the config files", StringComparison.Ordinal));
        Assert.StartsWith("the generated editorconfig ", notListed, StringComparison.Ordinal);
        Assert.EndsWith(".GeneratedMSBuildEditorConfig.editorconfig is not among the config files the build fed to the compiler for Clean", notListed, StringComparison.Ordinal);
        Assert.Equal(3, texts.Length);
        string buildProp = (string?)Assert.Single(ResultsOf(run, "SY-BUILDPROP"))["message"]!["text"] ?? string.Empty;
        Assert.Equal("GenerateMSBuildEditorConfigFile is 'false'", buildProp);
    }

    [Fact]
    public async Task ConsumerDeclaringCompilerVisibleItemMetadata_BuildsAndLintsCleanAsync()
    {
        // The SDK writes a [<full path>] section per AdditionalFiles item for this declaration: the real shape the check must accept.
        CopyCleanUnderTests();
        _repo.WriteFile("tests/Clean/extra.txt", "x");
        _repo.InsertIntoProject(
            TestProject,
            """
            <PropertyGroup><Sy11aTestTier>small</Sy11aTestTier></PropertyGroup>
            <ItemGroup>
              <CompilerVisibleItemMetadata Include="AdditionalFiles" MetadataName="SomeName" />
              <AdditionalFiles Include="extra.txt" SomeName="some value" />
            </ItemGroup>
            """);

        ToolRun run = await CheckTestProjectAsync();

        run.AssertExit(0);
        Assert.Empty(SyRuleIds(run));
        string generated = Assert.Single(Directory.GetFiles(Path.Combine(_repo.Root, "tests", "Clean", "obj"), "*.GeneratedMSBuildEditorConfig.editorconfig", SearchOption.AllDirectories));
        string[] lines = await File.ReadAllLinesAsync(generated, TestContext.Current.CancellationToken);
        Assert.Contains(lines, l => l.StartsWith('[', StringComparison.Ordinal) && l.EndsWith("extra.txt]", StringComparison.Ordinal));
        Assert.Contains("build_metadata.AdditionalFiles.SomeName = some value", lines, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ConsumerTargetFlippingIsTestProjectBeforeTheEditorConfigIsGenerated_IsSeenAsTierListFindingAsync()
    {
        // The evaluation says test project, the editorconfig and the recorded run-time value say it is not.
        CopyCleanUnderTests();
        _repo.InsertIntoProject(
            TestProject,
            """
            <PropertyGroup><IsTestProject>true</IsTestProject><Sy11aTestTier>small</Sy11aTestTier></PropertyGroup>
            <Target Name="FlipTestProject" BeforeTargets="GenerateMSBuildEditorConfigFileCore">
              <PropertyGroup><IsTestProject>false</IsTestProject></PropertyGroup>
            </Target>
            """);

        ToolRun run = await CheckTestProjectAsync();

        run.AssertExit(1);
        AssertSingleAt(
            run,
            "SY-TIERLIST",
            TestProject,
            1,
            "Clean's evaluation-time tier inputs differ from the values recorded at compile time: IsTestProject evaluated 'true' but the build recorded 'false'; if this is a legitimate difference, set the property explicitly in the project file");
    }

    [Fact]
    public async Task XunitV3TestProjectWithTheLargeTier_BuildsAndLintsCleanAsync()
    {
        // The xunit.v3 package targets set IsTestProject and IsTestingPlatformApplication; the evaluation-time capture must see them.
        // The project is on the canonical shape (SYT0003 to SYT0006): both versions come from a Directory.Packages.props with
        // central package management and no VersionOverride, and the package reference sits in the project, not in a
        // Directory.Build.props with an inline Version.
        UseCentralPackageVersions();
        _repo.WriteFile(
            "tests/Tests/Tests.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <OutputType>Exe</OutputType>
                <Sy11aTestTier>large</Sy11aTestTier>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Sy11a.Analyzers" PrivateAssets="all" />
                <PackageReference Include="xunit.v3" />
                <PackageReference Include="coverlet.MTP" />
              </ItemGroup>
            </Project>
            """);
        _repo.WriteFile(
            "tests/Tests/GreeterTests.cs",
            """
            using System;
            using System.Threading.Tasks;
            using Xunit;

            [assembly: CLSCompliant(false)]

            namespace Tests;

            public sealed class GreeterTests
            {
                [Fact]
                public async Task Greeting_IsNotEmptyAsync()
                {
                    await Task.Yield();

                    Assert.NotEmpty("hello");
                }
            }
            """);

        await _repo.CommitFixtureAsync();

        ToolRun run = await _repo.CheckCopiedAsync(Path.Combine("tests", "Tests"));

        run.AssertExit(0);
        Assert.Empty(SyRuleIds(run));
    }

    // The tier tests' project: the Clean fixture as a test project where SY-LAYOUT wants one, under tests/ of a git repository
    // rooted at the temp root (without git the repository root, and so the layout root, would be the project's own directory).
    private const string TestProject = "tests/Clean/Clean.csproj";

    private void CopyCleanUnderTests() => _repo.CopyFixture("Clean", Path.Combine("tests", "Clean"));

    private async Task<ToolRun> CheckTestProjectAsync()
    {
        await _repo.CommitFixtureAsync();
        return await _repo.CheckCopiedAsync(Path.Combine("tests", "Clean"));
    }

    // Central package management with the version of the package and of xunit.v3 and no VersionOverride; the package is
    // referenced by the projects themselves, so the injected Directory.Build.props (with its inline Version) goes.
    private void UseCentralPackageVersions()
    {
        File.Delete(Path.Combine(_repo.Root, "Directory.Build.props"));
        _repo.WriteFile(
            "Directory.Packages.props",
            $"""
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                <CentralPackageVersionOverrideEnabled>false</CentralPackageVersionOverrideEnabled>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Sy11a.Analyzers" Version="[{_repo.Policy.PackageVersion}]" />
                <PackageVersion Include="xunit.v3" Version="{XunitV3Version()}" />
                <PackageVersion Include="coverlet.MTP" Version="[10.1.0]" />
              </ItemGroup>
            </Project>
            """);
    }

    private static string XunitV3Version()
    {
        string props = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Directory.Packages.props"));
        Match match = XunitV3VersionPattern.Match(props);
        Assert.True(match.Success, "Directory.Packages.props pins no xunit.v3 version.");
        return match.Groups["version"].Value;
    }

    private static string[] TierListTexts(ToolRun run) =>
        [.. ResultsOf(run, "SY-TIERLIST").Select(r => (string?)r["message"]!["text"] ?? string.Empty)];

    private static void AssertGraphProblem(ToolRun run, string messagePart)
    {
        run.AssertExit(2);
        JsonNode problem = Assert.Single(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-GRAPH");
        Assert.Contains(messagePart, (string?)problem["message"]!["text"], StringComparison.Ordinal);
        Assert.DoesNotContain(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-BUILD");
        Assert.Equal("error", Property(run.Sarif, "sy11a.status"));
        Assert.Empty(Results(run.Sarif));
    }

    [GeneratedRegex("""<PackageVersion\s+Include="xunit\.v3"\s+Version="(?<version>[^"]+)"\s*/>""", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex XunitV3VersionPattern { get; }

    [GeneratedRegex(@"NU\d{4}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RestoreErrorCode { get; }
}
