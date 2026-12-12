using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Sy11a.Gate.Workspace;
using static Sy11a.Lint.Tests.InjectRepoOps;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The real <c>sy11a-lint check --changed --workspace</c> against a repository that does not reference <c>Sy11a.Analyzers</c>
/// (0006 step 2): the policy arrives through the inject, whatever the repository's own build files say, and the run leaves
/// nothing in the tree but the build's own output. The repository is the shared App -> Lib fixture; each test rewrites its
/// committed base and the next test's reset undoes it. CA1822 has warn effect in the shipped policy (0006 step 4), so the
/// new CA1822 finding these tests add is a warning on the change and does not fail the run on its own. The tests that assert on
/// the plain inject run (a bare base and one new instance method) share that run (<see cref="ScenarioRuns"/>).
/// </summary>
public sealed class ProfileInjectEndToEndTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private const string PlainInject = "bare base, one new instance method in the old file";

    private const string Instance = "    internal int Added() => 4;";

    private const string BannedConsole = "M:System.Console.WriteLine(System.String);use the logger\n";

    private const string TalkClass = "using System;\n\nnamespace App;\n\ninternal sealed class Talk\n{\n    internal void Say() => Console.WriteLine(\"hi\");\n}\n";

    private readonly ProfileRepoFixture _repo;

    public ProfileInjectEndToEndTests(ProfileRepoFixture repo)
        => _repo = repo;

    public async ValueTask InitializeAsync()
    {
        await _repo.ResetAsync();
        CleanWorkspace(_repo);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private const string BadLibClass = "namespace Fixture.Core;\n\ninternal sealed class Bad\n{\n    internal int Value() => 1;\n}\n";

    private static string Props(string properties) =>
        $"<Project>\n  <PropertyGroup>\n{properties}\n  </PropertyGroup>\n</Project>\n";

    // ---- item 6: findings arrive through the inject ----

    [Fact]
    public async Task ARepositoryWithoutAnAnalyzerReference_GetsThePolicyFindingsThroughTheInjectAsync()
    {
        (string props, int line, ProfileRun run, _) = await _repo.Runs.GetAsync(PlainInject, PlainInjectScenario());
        Assert.DoesNotContain("Sy11a.Analyzers", props, StringComparison.Ordinal);

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) == line);
        Assert.Empty(run.Failing);
        Assert.Empty(run.Problems);
    }

    // A base whose Directory.Build.props carries the property lines, a changed legacy file (the instance method), and the check.
    private async Task<ProfileRun> CheckLegacyChangeWithBuildPropsAsync(string propertyLines)
    {
        await PrepareBaseAsync(_repo, Props(propertyLines));
        _ = AddToLegacy(_repo, Instance);
        return await _repo.CheckAsync();
    }

    // ---- item 7: the probe fixture ----

    [Fact]
    public async Task ARepositoryThatTurnsAnalysisOffInItsOwnBuildFiles_StillGetsThePolicyFindingsAsync()
    {
        await PrepareBaseAsync(_repo, Props("    <AnalysisLevel>none</AnalysisLevel>\n    <EnforceCodeStyleInBuild>false</EnforceCodeStyleInBuild>"));
        _repo.Write("App/Probed.cs", "namespace App;\n\ninternal sealed class Probed\n{\n    internal int Value() => 1;\n\n    internal static void Discarded()\n    {\n        int.Parse(\"1\");\n    }\n}\n");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is "App/Probed.cs" && ProfileRun.LineOf(f) is 5);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "IDE0058" && ProfileRun.PathOf(f) is "App/Probed.cs");
        Assert.Empty(run.Problems);
    }

    [Fact]
    public async Task ANoWarnInTheRepositorysBuildFiles_IsABypassInForceAndTheRunStillCompletesAsync()
    {
        ProfileRun run = await CheckLegacyChangeWithBuildPropsAsync("    <NoWarn>$(NoWarn);CA1822</NoWarn>");

        // R-021 as the code behaves today: the bypass is listed at its line in the build file, it covers the changed file, it
        // does not fail the run, and the suppressed rule produces no failing finding.
        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.Empty(run.Failing);
        Assert.DoesNotContain(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822");
        Assert.Empty(run.Problems);
        JsonNode bypass = Assert.Single(run.Bypasses, b => (string)b["ruleId"]! is "SY-NOWARN");
        Assert.Equal("Directory.Build.props", (string)bypass["path"]!);
        Assert.Equal([Legacy], [.. bypass["coversChangedFiles"]!.AsArray().Select(n => (string)n!)]);
    }

    // ---- item 8 (R-004): nothing new in the tree ----

    [Fact]
    public async Task TheRun_LeavesNoDocumentationFileAndNoOtherNewFileOutsideBuildOutputAsync()
    {
        (_, _, ProfileRun run, TreeChange tree) = await _repo.Runs.GetAsync(PlainInject, PlainInjectScenario());

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        string[] created = [.. tree.FilesAfter.Except(tree.FilesBefore, StringComparer.Ordinal)];
        Assert.DoesNotContain(created, f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        Assert.All(created, f => Assert.True(IsBuildOutput(f), $"{f} is new in the tree and is not build output."));
        string[] addedStatus = [.. tree.StatusAfter.Except(tree.StatusBefore, StringComparer.Ordinal)];
        Assert.All(addedStatus, line => Assert.True(line.StartsWith("!! ", StringComparison.Ordinal) && (line.EndsWith("/bin/", StringComparison.Ordinal) || line.EndsWith("/obj/", StringComparison.Ordinal)), line));
    }

    [Fact]
    public async Task ARepositoryThatGeneratesItsOwnDocumentationFile_KeepsItWhereTheSdkPutsItAsync()
    {
        await PrepareBaseAsync(_repo, Props("    <GenerateDocumentationFile>true</GenerateDocumentationFile>"));
        _ = AddToLegacy(_repo, Instance);
        string[] filesBefore = Files(_repo);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        string[] appDocumentation = Directory.GetFiles(_repo.FullPath("App/obj"), "App.xml", SearchOption.AllDirectories);
        Assert.NotEmpty(appDocumentation);
        string[] created = [.. Files(_repo).Except(filesBefore, StringComparer.Ordinal)];
        Assert.All(created, f => Assert.True(IsBuildOutput(f), $"{f} is new in the tree and is not build output."));
    }

    // ---- item 9: the repository's own build hooks keep working, and the inject still arrives ----

    [Fact]
    public async Task ARepositoryCustomBeforeFile_StillRunsAndStaysABypassInForceAsync()
    {
        // Markers go to each project's obj/: the sandboxed build (decision 0009) sees a closed /tmp, so a file the build writes
        // into the workspace under /tmp never reaches the host.
        await PrepareBaseAsync(
            _repo,
            Props("    <CustomBeforeMicrosoftCommonTargets>$(MSBuildThisFileDirectory)before.targets</CustomBeforeMicrosoftCommonTargets>"),
            ("before.targets", "<Project>\n  <Target Name=\"RepositoryBeforeFileRan\" BeforeTargets=\"CoreCompile\">\n    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/obj/before-$(MSBuildProjectName).txt\" Lines=\"ran\" Overwrite=\"true\" />\n  </Target>\n</Project>\n"));
        int line = AddToLegacy(_repo, Instance);

        ProfileRun run = await _repo.CheckAsync();

        Assert.True(File.Exists(_repo.FullPath("App/obj/before-App.txt")), "the repository's CustomBeforeMicrosoftCommonTargets file did not run for App." + Environment.NewLine + run.Describe());
        Assert.True(File.Exists(_repo.FullPath("Lib/obj/before-Lib.txt")), "the repository's CustomBeforeMicrosoftCommonTargets file did not run for Lib.");
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) == line);
        Assert.Contains(run.Bypasses, b => (string)b["ruleId"]! is "SY-BUILDPROP" && (string)b["path"]! is "Directory.Build.props");
    }

    [Fact]
    public async Task TheInjectsOwnProfileModeSignal_IsNotABuildPropBypassAsync()
    {
        (_, _, ProfileRun run, _) = await _repo.Runs.GetAsync(PlainInject, PlainInjectScenario());

        Assert.DoesNotContain(run.Bypasses, b => (string)b["ruleId"]! is "SY-BUILDPROP");
        Assert.DoesNotContain(run.Failing, f => ProfileRun.RuleOf(f) is "SY-BUILDPROP");
        Assert.Empty(run.Problems);
    }

    [Fact]
    public async Task ARepositoryBuildFileThatSetsTheProfileModeSignal_IsABuildPropBypassAsync()
    {
        ProfileRun run = await CheckLegacyChangeWithBuildPropsAsync("    <Sy11aProfileMode>true</Sy11aProfileMode>");

        Assert.Contains(run.Bypasses, b => (string)b["ruleId"]! is "SY-BUILDPROP" && (string)b["path"]! is "Directory.Build.props");
    }

    [Fact]
    public async Task AProjectWithImportDirectoryBuildTargetsFalse_StillGetsTheInjectAsync()
    {
        // Markers go to each project's obj/ (see ARepositoryCustomBeforeFile_StillRunsAndStaysABypassInForceAsync).
        string app = _repo.Read("App/App.csproj")
            .Replace("<TargetFramework>net11.0</TargetFramework>", "<TargetFramework>net11.0</TargetFramework>\n    <ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets>", StringComparison.Ordinal)
            .Replace("</Project>", "  <Import Project=\"App.own.targets\" />\n</Project>", StringComparison.Ordinal);
        await PrepareBaseAsync(
            _repo,
            BareProps,
            ("App/App.csproj", app),
            ("App/App.own.targets", "<Project>\n  <Target Name=\"OwnTargetsRan\" BeforeTargets=\"CoreCompile\">\n    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/obj/own-targets.txt\" Lines=\"ran\" Overwrite=\"true\" />\n  </Target>\n</Project>\n"),
            ("Directory.Build.targets", "<Project>\n  <Target Name=\"RepositoryTargetsRan\" BeforeTargets=\"CoreCompile\">\n    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/obj/repository-targets-$(MSBuildProjectName).txt\" Lines=\"ran\" Overwrite=\"true\" />\n  </Target>\n</Project>\n"));
        int line = AddToLegacy(_repo, Instance);

        ProfileRun run = await _repo.CheckAsync();

        // The premise: App skips Directory.Build.targets, Lib does not, and App's own targets file runs.
        Assert.False(File.Exists(_repo.FullPath("App/obj/repository-targets-App.txt")), "App imported Directory.Build.targets although it set ImportDirectoryBuildTargets=false.");
        Assert.True(File.Exists(_repo.FullPath("Lib/obj/repository-targets-Lib.txt")), "Lib did not import Directory.Build.targets.");
        Assert.True(File.Exists(_repo.FullPath("App/obj/own-targets.txt")), "App's own targets file did not run.");
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) == line);
    }

    [Fact]
    public async Task ARepositoryThatTreatsWarningsAsErrors_DoesNotStopTheBuildAndTheFindingsAreReportedAsync()
    {
        await PrepareBaseAsync(
            _repo,
            BareProps,
            ("Lib/Warn.cs", "namespace Fixture.Core;\n\ninternal sealed class Warn\n{\n    internal static void Unused()\n    {\n        int never;\n    }\n}\n"),
            ("Directory.Build.targets", Props("    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n    <WarningsAsErrors>$(WarningsAsErrors);CS0168;CA1822</WarningsAsErrors>\n    <CodeAnalysisTreatWarningsAsErrors>true</CodeAnalysisTreatWarningsAsErrors>")));
        int line = AddToLegacy(_repo, Instance);

        ProfileRun run = await _repo.CheckAsync();

        // CS0168 in the unchanged Lib/Warn.cs would be a compile error, and the run SY-NOTBUILT, if the repository's setting won.
        Assert.DoesNotContain(run.Problems, p => (string)p["id"]! is "SY-NOTBUILT" or "SY-BUILD");
        run.AssertExit(0);
        Assert.Empty(run.Failing);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) == line);
    }

    // ---- "findings never stop the build": the policy's error-level rules are demoted in the build, not in the verdict ----

    [Fact]
    public async Task AFindingOfADemotedRuleOnAChangedLine_IsAWarningWithThePolicyLevel_WhileOneInAnUnchangedLibFileStopsNothingAsync()
    {
        await PrepareBaseAsync(_repo, BareProps, ("Lib/Bad.cs", BadLibClass));
        int line = AddToLegacy(_repo, Instance);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.DoesNotContain(run.Problems, p => (string)p["id"]! is "SY-NOTBUILT" or "SY-BUILD");
        JsonNode finding = Assert.Single(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) == line);
        Assert.Equal(("error", "quality", "warn"), ((string)finding["level"]!, (string)finding["kind"]!, (string)finding["effect"]!));
        Assert.DoesNotContain(run.Failing.Concat(run.Warnings).Concat(run.Nearby), f => ProfileRun.PathOf(f) is "Lib/Bad.cs");
        Assert.True(run.UnchangedFileFindings > 0, "the finding in the unchanged Lib file is counted, not hidden." + Environment.NewLine + run.Describe());
    }

    [Fact]
    public async Task AFindingOfADemotedRuleInAnUnchangedLibFile_AloneLeavesTheRunCleanAsync()
    {
        await PrepareBaseAsync(_repo, BareProps, ("Lib/Bad.cs", BadLibClass));
        _repo.Write(Legacy, _repo.Read(Legacy).Replace("// the second legacy method", "// the second legacy method, edited", StringComparison.Ordinal));

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.Empty(run.Problems);
        Assert.Empty(run.Failing);
        Assert.True(run.UnchangedFileFindings > 0, run.Describe());
    }

    // ---- #432: a file name never grants the test-project relaxations; the project's test status does ----

    [Fact]
    public async Task AProductionProjectNamingTheTestProjectsConfig_GetsNoTestRelaxationsAsync()
    {
        await PrepareBaseAsync(
            _repo,
            BareProps,
            ("App/App.csproj", AppProjectWith("  <ItemGroup>\n    <EditorConfigFiles Include=\"../config/Sy11a.Analyzers.TestProjects.globalconfig\" />\n  </ItemGroup>\n")),
            ("config/Sy11a.Analyzers.TestProjects.globalconfig", "is_global = true\ndotnet_diagnostic.CA1707.severity = none\n"));
        _repo.Write(NamedFile, NamedClass);

        ProfileRun run = await _repo.CheckAsync();

        // CA1707 is relaxed (none) only by the TestProjects globalconfig; in the policy it is an error-level rule with warn
        // effect, so on a production project's changed line it is a warning carrying the policy level, not absent.
        run.AssertExit(0);
        Assert.Empty(run.Failing);
        JsonNode finding = Assert.Single(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1707" && ProfileRun.PathOf(f) is NamedFile);
        Assert.Equal((NamedLine, "error", "warn"), (ProfileRun.LineOf(finding), (string)finding["level"]!, (string)finding["effect"]!));
        Assert.DoesNotContain(run.Problems, p => (string)p["id"]! is "SY-NOTBUILT" or "SY-BUILD");
    }

    [Fact]
    public async Task ATestProject_StillGetsTheTestRelaxationsAsync()
    {
        await PrepareBaseAsync(
            _repo,
            BareProps,
            ("App/App.csproj", AppProjectWith("  <PropertyGroup>\n    <IsTestProject>true</IsTestProject>\n  </PropertyGroup>\n")));
        _repo.Write(NamedFile, NamedClass);

        ProfileRun run = await _repo.CheckAsync();

        // The file was analysed (CA1822 is not relaxed for test projects) ...
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is NamedFile && ProfileRun.LineOf(f) == NamedLine);
        // ... but the underscore that the TestProjects globalconfig relaxes is no finding at all.
        Assert.DoesNotContain(run.Failing.Concat(run.Warnings).Concat(run.Nearby), f => ProfileRun.RuleOf(f) is "CA1707");
        Assert.DoesNotContain(run.Problems, p => (string)p["id"]! is "SY-NOTBUILT" or "SY-BUILD");
    }

    private const string NamedFile = "App/Named.cs";

    private const int NamedLine = 5;

    // A public instance method with an underscore (CA1707) that does not use `this` (CA1822), on line 5.
    private const string NamedClass = "namespace App;\n\npublic sealed class Named\n{\n    public int Value_Twice() => 2;\n}\n";

    private string AppProjectWith(string addition)
        => _repo.Read("App/App.csproj").Replace("</Project>", addition + "\n</Project>", StringComparison.Ordinal);

    // ---- item 10: the profile output carries no arch-owned id ----

    [Fact]
    public async Task ACodeShapeTheArchitectureGateOwns_NeverAppearsInTheProfileOutputAsync()
    {
        await PrepareBaseAsync(_repo, BareProps);
        _repo.Write("App/Complex.cs", ComplexClass());

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        // The file was analysed (its instance method not using `this` is a policy finding, a warning on the change) ...
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is "App/Complex.cs");
        // ... but the method over the complexity threshold (SYA0101) is the architecture gate's, not this report's.
        string[] ids = [.. run.Failing.Concat(run.Warnings).Concat(run.Nearby).Select(f => ProfileRun.RuleOf(f))];
        Assert.Empty(ids.Intersect(ProfileRuleOwnership.ArchOwnedIds, StringComparer.Ordinal));
    }

    // ---- item 11 (R-070): the house BannedSymbols.txt comes from the workspace ----

    [Fact]
    public async Task ABannedSymbolsFileInTheWorkspace_IsInjectedAndItsBannedCallIsReportedAsync()
    {
        await PrepareBaseAsync(_repo, BareProps);
        await File.WriteAllTextAsync(Path.Combine(_repo.Workspace, "BannedSymbols.txt"), BannedConsole, TestContext.Current.CancellationToken);
        _repo.Write("App/Talk.cs", TalkClass);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(1);
        Assert.Contains(run.Failing, f => ProfileRun.RuleOf(f) is "RS0030" && ProfileRun.PathOf(f) is "App/Talk.cs");
    }

    [Fact]
    public async Task ABannedSymbolsFileAtTheRepositoryRoot_IsNotInjectedAsync()
    {
        await PrepareBaseAsync(_repo, BareProps);
        _repo.Write("BannedSymbols.txt", BannedConsole);
        _repo.Write("App/Talk.cs", TalkClass);

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is "App/Talk.cs");
        Assert.DoesNotContain(run.Failing.Concat(run.Warnings).Concat(run.Nearby), f => ProfileRun.RuleOf(f) is "RS0030");
    }

    // The class's shared scenario (#864): the base rewritten with a Directory.Build.props that references nothing, one new
    // instance method in the old file, one run. Captured with it: the props the base holds, the method's line, and the tree's
    // files and git status right before and after the run.
    private Func<Task<PlainInjectOutcome>> PlainInjectScenario()
    {
        return async () =>
        {
            await PrepareBaseAsync(_repo, BareProps);
            string props = _repo.Read("Directory.Build.props");
            int line = AddToLegacy(_repo, Instance);
            string[] filesBefore = Files(_repo);
            string[] statusBefore = await StatusAsync(_repo);

            ProfileRun run = await _repo.CheckAsync();

            return new PlainInjectOutcome(props, line, run, new TreeChange(filesBefore, statusBefore, Files(_repo), await StatusAsync(_repo)));
        };
    }

    private sealed record PlainInjectOutcome(string Props, int Line, ProfileRun Run, TreeChange Tree);

    private sealed record TreeChange(string[] FilesBefore, string[] StatusBefore, string[] FilesAfter, string[] StatusAfter);

    // A file the build wrote: the bin or the obj folder of one of the two projects.
    private static bool IsBuildOutput(string relativePath)
    {
        foreach (string project in new[] { "App", "Lib" })
        {
            if (relativePath.StartsWith(project + "/bin/", StringComparison.Ordinal)
                || relativePath.StartsWith(project + "/obj/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // One instance method with twenty branches: over the cyclomatic-complexity threshold of 15, and not using `this`.
    private static string ComplexClass()
    {
        StringBuilder code = new();
        _ = code.Append("namespace App;\n\ninternal sealed class Complex\n{\n    internal int Branchy(int value)\n    {\n        int total = 0;\n");
        for (int i = 0; i < 20; i++)
        {
            _ = code.Append(CultureInfo.InvariantCulture, $"        if (value == {i})\n        {{\n            total++;\n        }}\n\n");
        }

        _ = code.Append("        return total;\n    }\n}\n");
        return code.ToString();
    }
}
