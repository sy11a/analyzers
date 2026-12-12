using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The lint's compiled projects are built from the build logger's record; these cases pin the mapping the manifest reader used to own.
/// </summary>
public sealed class BuildEvidenceProjectsTests
{
    private const string ProjectDirectory = "/work/App";
    private const string ProjectFile = "/work/App/App.csproj";

    private static Dictionary<string, string> Properties(params (string Name, string Value)[] more)
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["MSBuildProjectDirectory"] = ProjectDirectory };
        foreach ((string name, string value) in more)
        {
            properties[name] = value;
        }

        return properties;
    }

    private static BuildEvidenceTask Compile(params BuildEvidenceTaskParameter[] inputs) =>
        Csc("/sdk/Roslyn/Microsoft.Build.Tasks.CodeAnalysis.dll", "/sdk/Roslyn/bincore/csc", inputs);

    private static BuildEvidenceProject Entry(string tfm, BuildEvidenceTask[] tasks, Dictionary<string, string>? properties = null, params BuildEvidenceItem[] packages) =>
        Project(ProjectFile, tfm, tasks, properties ?? Properties(), packages);

    private static (IReadOnlyList<CompiledProject> Projects, List<ToolProblem> Problems) Build(params BuildEvidenceProject[] entries)
    {
        List<ToolProblem> problems = [];
        return (BuildEvidenceProjects.Build(Record(entries), problems, liveLogger: false), problems);
    }

    private static CompiledProject Single(BuildEvidenceProject entry)
    {
        (IReadOnlyList<CompiledProject> projects, List<ToolProblem> problems) = Build(entry);
        Assert.Empty(problems);
        return Assert.Single(projects);
    }

    [Fact]
    public void EntryWithOneCsc_IsOneCompiledProjectNamedAfterItsFile()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile(Parameter("ErrorLog", "/run/a.sarif,version=2.1"))]));

        Assert.Equal("App", project.ProjectName);
        Assert.Equal("net10.0", project.TargetFramework);
        Assert.Equal(ProjectFile, project.ProjectPath);
        Assert.Equal("/run/a.sarif", project.SarifPath);
    }

    [Fact]
    public void EntryWithTwoCsc_IsABuildLogProblemAndNoProject()
    {
        (IReadOnlyList<CompiledProject> projects, List<ToolProblem> problems) = Build(Entry("net10.0", [Compile(), Compile()]));

        Assert.Empty(projects);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.Contains(ProjectFile, problem.Message, StringComparison.Ordinal);
        Assert.Contains("2 Csc", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EntryWithoutCsc_IsSkippedWithoutAProblem()
    {
        (IReadOnlyList<CompiledProject> projects, List<ToolProblem> problems) = Build(
            Entry("net10.0", [EditorConfig(Parameter("FileName", "/x/a.editorconfig"))]),
            Entry("net9.0", []));

        Assert.Empty(projects);
        Assert.Empty(problems);
    }

    // A Csc in another configuration is only listed: the outer row stays without a compile, so the project is not built (SY-NOTBUILT).
    [Fact]
    public void OuterEntryWithoutCsc_IsNotCompiled_EvenWhenAnotherConfigurationCompiled()
    {
        BuildEvidence record = Record(
            [Entry("net10.0", [])],
            outerConfiguration: "Debug",
            otherConfigurations: [OtherConfiguration(ProjectFile, "Release", compiled: true, "net10.0")]);
        List<ToolProblem> problems = [];

        IReadOnlyList<CompiledProject> projects = BuildEvidenceProjects.Build(record, problems, liveLogger: false);

        Assert.Empty(projects);
        Assert.Empty(problems);
    }

    [Fact]
    public void TwoTargetFrameworksOfOneProject_AreTwoProjects()
    {
        (IReadOnlyList<CompiledProject> projects, List<ToolProblem> problems) = Build(
            Entry("net9.0", [Compile(Parameter("ErrorLog", "/run/one.sarif"))]),
            Entry("net10.0", [Compile(Parameter("ErrorLog", "/run/two.sarif"))]));

        Assert.Empty(problems);
        Assert.Equal(["net10.0", "net9.0"], [.. projects.Select(p => p.TargetFramework)]);
        Assert.Equal(["/run/two.sarif", "/run/one.sarif"], [.. projects.Select(p => p.SarifPath)]);
    }

    [Fact]
    public void Projects_AreOrderedByProjectPathThenTargetFramework()
    {
        BuildEvidenceProject[] entries =
        [
            Project("/work/B/B.csproj", "net9.0", [Compile()], Properties()),
            Project("/work/A/A.csproj", "net9.0", [Compile()], Properties()),
            Project("/work/A/A.csproj", "net10.0", [Compile()], Properties()),
            Project("/work/A/A.csproj", "net8.0", [Compile()], Properties()),
        ];

        (IReadOnlyList<CompiledProject> projects, _) = Build(entries);

        Assert.Equal(
            [("/work/A/A.csproj", "net10.0"), ("/work/A/A.csproj", "net8.0"), ("/work/A/A.csproj", "net9.0"), ("/work/B/B.csproj", "net9.0")],
            [.. projects.Select(p => (p.ProjectPath, p.TargetFramework))]);
    }

    [Fact]
    public void RelativeItemSpecs_AreCombinedWithTheProjectDirectory_AndDotDotCollapsesExceptWhereTheTrustRuleKeepsItRaw()
    {
        CompiledProject project = Single(Entry("net10.0",
        [
            Compile(
                Parameter("Sources", "A.cs", "sub/../B.cs", "../Shared/C.cs", "/abs/D.cs"),
                Parameter("AnalyzerConfigFiles", "../.editorconfig"),
                Parameter("Analyzers", "../../pkg/a.dll"),
                Parameter("AdditionalFiles", "extra/list.txt")),
        ]));

        Assert.Equal(["/work/App/A.cs", "/work/App/B.cs", "/work/Shared/C.cs", "/abs/D.cs"], project.CompileFiles);
        Assert.Equal(["/work/.editorconfig"], project.ConfigFiles);
        // #867: /work/App does not exist, so the trust rule keeps the Analyzers spelling raw (the other kinds collapse).
        Assert.Equal(["/work/App/../../pkg/a.dll"], project.Analyzers);
        Assert.Equal(["/work/App/extra/list.txt"], project.AdditionalFiles);
    }

    // Issue #478: the compile-time hashes are keyed by the same normalized path as AdditionalFiles and ConfigFiles, so the
    // banned-symbols check finds the copy's hash under the entry it found in AdditionalFiles.
    [Fact]
    public void InputFileHashes_AreKeyedByTheNormalizedPath_LikeAdditionalFiles()
    {
        BuildEvidenceTask csc = Compile(
            Parameter("AnalyzerConfigFiles", "../.editorconfig"),
            Parameter("AdditionalFiles", "extra/list.txt", "/run/house-rules/BannedSymbols.txt")) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["extra/list.txt"] = "aa",
                ["/run/house-rules/BannedSymbols.txt"] = "bb",
                ["../.editorconfig"] = "unstable",
            },
        };

        CompiledProject project = Single(Entry("net10.0", [csc]));

        Assert.Equal(["/work/App/extra/list.txt", "/run/house-rules/BannedSymbols.txt"], project.AdditionalFiles);
        // #867: "../.editorconfig" is also keyed under its kept raw spelling (/work/App does not exist).
        Assert.Equal(4, project.InputFileHashes.Count);
        Assert.Equal("unstable", project.InputFileHashes["/work/App/../.editorconfig"]);
        Assert.Equal("aa", project.InputFileHashes[project.AdditionalFiles[0]]);
        Assert.Equal("bb", project.InputFileHashes[project.AdditionalFiles[1]]);
        Assert.Equal("unstable", project.InputFileHashes[project.ConfigFiles[0]]);
    }

    [Fact]
    public void InputFileHashes_TwoSpecsOfOneFile_AreOneEntry()
    {
        BuildEvidenceTask csc = Compile(Parameter("AdditionalFiles", "a.txt")) with
        {
            InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.txt"] = "first",
                ["sub/../a.txt"] = "second",
            },
        };

        CompiledProject project = Single(Entry("net10.0", [csc]));

        // #867: the collapsed key is shared; "sub/../a.txt" (/work/App/sub does not exist) is also keyed raw.
        Assert.Equal(["/work/App/a.txt", "/work/App/sub/../a.txt"], [.. project.InputFileHashes.Keys.Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void InputFileHashes_AreEmpty_WhenTheRecordHasNone()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile(Parameter("AdditionalFiles", "extra/list.txt"))]));

        Assert.Empty(project.InputFileHashes);
    }

    [Fact]
    public void OnUnix_BackslashesInItemSpecsAreKept()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        CompiledProject project = Single(Entry("net10.0", [Compile(Parameter("Sources", @"sub\A.cs", @"B\C.cs"))]));

        Assert.Equal([@"/work/App/sub\A.cs", @"/work/App/B\C.cs"], project.CompileFiles);
    }

    [Fact]
    public void NoWarnAndWarningsNotAsErrors_SplitOnSemicolonAndCommaAndDropBlanks()
    {
        CompiledProject project = Single(Entry("net10.0",
        [
            Compile(
                Parameter("DisabledWarnings", "CA1707; 1701,CA1031 ;;,"),
                Parameter("WarningsNotAsErrors", "CS0168,CS0219;IDE0001")),
        ]));

        Assert.Equal(["CA1707", "1701", "CA1031"], project.NoWarn);
        Assert.Equal(["CS0168", "CS0219", "IDE0001"], project.WarningsNotAsErrors);
    }

    [Fact]
    public void NoWarnWithoutTheInputs_IsEmpty()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()]));

        Assert.Empty(project.NoWarn);
        Assert.Empty(project.WarningsNotAsErrors);
    }

    [Theory]
    [InlineData("/run/a.sarif,version=2.1", "/run/a.sarif")]
    [InlineData("/run/a.sarif,VERSION=2.1", "/run/a.sarif")]
    [InlineData("/run/a.sarif", "/run/a.sarif")]
    [InlineData("/run/a,b/x.sarif,version=2.1", "/run/a,b/x.sarif")]
    [InlineData("/run/a,b/x.sarif", "/run/a,b/x.sarif")]
    public void SarifPath_StripsOnlyATrailingVersionSuffix(string errorLog, string expected)
    {
        CompiledProject project = Single(Entry("net10.0", [Compile(Parameter("ErrorLog", errorLog))]));

        Assert.Equal(expected, project.SarifPath);
    }

    [Fact]
    public void MissingErrorLog_KeepsTheProjectWithAnEmptySarifPath()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile(Parameter("Sources", "A.cs"))]));

        Assert.Equal(string.Empty, project.SarifPath);
        Assert.Equal(["/work/App/A.cs"], project.CompileFiles);
    }

    [Theory]
    [InlineData("/opt/dotnet/sdk/10.0.106")]
    [InlineData("/opt/dotnet/sdk/10.0.106/")]
    public void NetCoreRootAndSdkDirVersion_ComeFromTheMsBuildBinPath(string binPath)
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()], Properties(("MSBuildBinPath", binPath))));

        Assert.Equal("/opt/dotnet/", project.Properties["NetCoreRoot"]);
        Assert.Equal("10.0.106", project.Properties["Sy11aSdkDirVersion"]);
    }

    [Fact]
    public void NetCoreRootFromTheMsBuildBinPath_WinsOverAnEvaluatedValue()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()],
            Properties(("MSBuildBinPath", "/opt/dotnet/sdk/10.0.106"), ("NetCoreRoot", "/evil/"), ("Sy11aSdkDirVersion", "1.0.0"))));

        Assert.Equal("/opt/dotnet/", project.Properties["NetCoreRoot"]);
        Assert.Equal("10.0.106", project.Properties["Sy11aSdkDirVersion"]);
    }

    [Fact]
    public void TierValues_PreferThePropertyItemsValueAndTheEvalValuesAreTheEvaluatedOnes()
    {
        BuildEvidenceTask editorConfig = EditorConfig(Parameter("PropertyItems",
            Item("IsTestProject", ("Value", "false")),
            Item("Sy11aTestTier", ("Value", "medium")),
            Item("Sy11aShapeHasXunit3", ("Value", "true")),
            Item("Sy11aTestSupport", ("Value", "true")),
            Item("SomethingElse", ("Value", "x"))));
        Dictionary<string, string> properties = Properties(
            ("IsTestProject", "true"), ("IsTestingPlatformApplication", "true"), ("Sy11aTestTier", "small"), ("Sy11aShapeHasXunit3", "false"), ("Sy11aTestSupport", "false"));

        CompiledProject project = Single(Entry("net10.0", [editorConfig, Compile()], properties));

        Assert.Equal("false", project.Properties["IsTestProject"]);
        Assert.Equal("medium", project.Properties["Sy11aTestTier"]);
        Assert.Equal("true", project.Properties["Sy11aShapeHasXunit3"]);
        // Not named by PropertyItems: the evaluated value stays.
        Assert.Equal("true", project.Properties["IsTestingPlatformApplication"]);
        Assert.Equal("true", project.Properties["Sy11aEvalIsTestProject"]);
        Assert.Equal("true", project.Properties["Sy11aEvalIsTestingPlatformApplication"]);
        Assert.Equal("small", project.Properties["Sy11aEvalTestTier"]);
        Assert.Equal("true", project.Properties["Sy11aTestSupport"]);
        Assert.Equal("false", project.Properties["Sy11aEvalTestSupport"]);
        Assert.Equal(["IsTestProject", "Sy11aTestTier", "Sy11aShapeHasXunit3", "Sy11aTestSupport", "SomethingElse"], project.CompilerVisibleProperties);
    }

    [Fact]
    public void TierValuesWithoutAnEditorConfigTask_AreTheEvaluatedOnes()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()], Properties(("Sy11aTestTier", "small"), ("IsTestProject", "true"))));

        Assert.Equal("small", project.Properties["Sy11aTestTier"]);
        Assert.Equal("small", project.Properties["Sy11aEvalTestTier"]);
        Assert.Equal("true", project.Properties["IsTestProject"]);
        Assert.Equal("true", project.Properties["Sy11aEvalIsTestProject"]);
        Assert.Empty(project.CompilerVisibleProperties);
    }

    // Flipped by #1246 ruling 3: MSBuild compares the flag untrimmed (`'$(IsTestProject)' == 'true'`), so the record keeps it
    // verbatim; trimmed, a multi-line true would pick the lenient test role MSBuild never gave the project.
    [Fact]
    public void ATestFlagSpanningLines_IsKeptVerbatim()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()], Properties(("IsTestProject", "\n  true\n  "))));

        Assert.Equal("\n  true\n  ", project.Properties["Sy11aEvalIsTestProject"]);
        Assert.Equal("\n  true\n  ", project.Properties["IsTestProject"]);
    }

    // U1 (#1246 ruling 3): a padded safe value is recorded as MSBuild compares it, untrimmed; a path-building property is
    // still trimmed, since it is joined into full paths and decides nothing (M7, T74).
    [Fact]
    public void APaddedPolicyValue_StaysPadded_WhileAPaddedProjectDirectoryIsTrimmed()
    {
        Dictionary<string, string> properties = Properties(("TreatWarningsAsErrors", " true "));
        properties["MSBuildProjectDirectory"] = "\n  " + ProjectDirectory + "  \n";

        CompiledProject project = Single(Entry("net10.0", [Compile()], properties));

        Assert.Equal(" true ", project.Properties["TreatWarningsAsErrors"]);
        Assert.Equal(ProjectDirectory, project.Properties["MSBuildProjectDirectory"]);
    }

    // B2 (#1246 ruling 1): the imports the evaluation recorded reach the compiled project, in their recorded order.
    [Fact]
    public void TheRecordedImports_ReachTheCompiledProjectInOrder()
    {
        string[] imports = ["/work/Directory.Build.props", "/work/eng/tier.props", SdkImport];

        CompiledProject project = Single(Project(ProjectFile, "net10.0", [Compile()], Properties(), imports: imports));

        Assert.Equal(imports, ImportPaths(project.Imports));
    }

    // B2: every project that compiles imports the SDK's C# targets, so a compile with no import means the import events
    // were off; the lint fails closed and drops the project rather than read "imports nothing".
    // The newline and backtick rows fail on 78e632bb (#1246 review, minor 3): the project path reached the message raw.
    [Theory]
    [InlineData(ProjectFile, ProjectFile)]
    [InlineData("/work/App\n/App.csproj", "/work/App\\u000A/App.csproj")]
    [InlineData("/work/`App`/App.csproj", "/work/\\u0060App\\u0060/App.csproj")]
    public void EntryWithOneCscAndNoImport_IsABuildLogProblemAndNoProject(string projectFile, string shown)
    {
        (IReadOnlyList<CompiledProject> projects, List<ToolProblem> problems) = Build(
            Project(projectFile, "net10.0", [Compile()], Properties(), imports: []));

        Assert.Empty(projects);
        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SY-BUILDLOG", problem.Id);
        Assert.Equal(shown + ": the record names no imports for the project; the import events were off", problem.Message);
    }

    [Fact]
    public void EveryExpectedPropertyIsPresent_AnUnrecordedOneIsEmpty()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()], Properties(("TreatWarningsAsErrors", "true"))));

        Assert.All(ProjectPropertyNames.Expected, name => Assert.True(project.Properties.ContainsKey(name), name));
        Assert.Equal("true", project.Properties["TreatWarningsAsErrors"]);
        Assert.Equal(string.Empty, project.Properties["RunAnalyzers"]);
    }

    [Fact]
    public void PackageReferences_ListEveryIdAndVersionOverrideMetadataGoesToVersionOverrides()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()], properties: null,
            Item("Sy11a.Analyzers", ("VersionOverride", "[1.2.3]")),
            Item("Other"),
            Item("Blank", ("VersionOverride", string.Empty))));

        Assert.Equal(["Sy11a.Analyzers", "Other", "Blank"], project.PackageReferences);
        KeyValuePair<string, string> pinned = Assert.Single(project.VersionOverrides);
        Assert.Equal("Sy11a.Analyzers", pinned.Key);
        Assert.Equal("[1.2.3]", pinned.Value);
    }

    [Fact]
    public void DirectoriesAndGeneratedFiles_AreFullPaths()
    {
        Dictionary<string, string> properties = Properties(
            ("BaseIntermediateOutputPath", "obj/"),
            ("IntermediateOutputPath", "obj/Debug/net10.0/"),
            ("OutDir", "bin/Debug/net10.0/"),
            ("BaseOutputPath", "bin/"),
            ("Sy11aGeneratedCodeConfigFile", "obj/App.Sy11aGeneratedCode.globalconfig"));

        CompiledProject project = Single(Entry("net10.0", [Compile()], properties));

        AssertFullPathDirectories(project);
    }

    private static void AssertFullPathDirectories(CompiledProject project)
    {
        Assert.Equal(["/work/App/obj/", "/work/App/obj/Debug/net10.0/"], project.IntermediateDirectories);
        Assert.Equal(["/work/App/bin/Debug/net10.0/"], project.OutputDirectories);
        Assert.Equal("/work/App/bin/", project.Properties["BaseOutputPath"]);
        Assert.Equal("/work/App/obj/", project.Properties["BaseIntermediateOutputPath"]);
        Assert.Equal("/work/App/obj/App.Sy11aGeneratedCode.globalconfig", project.Properties["Sy11aGeneratedCodeConfigFile"]);
        Assert.Equal("/work/App/obj/Debug/net10.0/App.GeneratedMSBuildEditorConfig.editorconfig", project.Properties["GeneratedMSBuildEditorConfigFile"]);
    }

    // #841: the SDK's Linux defaults hold backslashes; the gate folds them like MSBuild does, so generated-file checks match the real directories.
    private static Dictionary<string, string> LinuxSdkDefaults()
    {
        return Properties(
            ("BaseIntermediateOutputPath", @"obj\"),
            ("IntermediateOutputPath", @"obj\Debug/net10.0/"),
            ("OutDir", @"bin\Debug/net10.0/"),
            ("BaseOutputPath", @"bin\"),
            ("Sy11aGeneratedCodeConfigFile", @"obj\App.Sy11aGeneratedCode.globalconfig"));
    }

    [Fact]
    public void OnUnix_TheLinuxSdkDefaultsWithBackslashes_YieldSlashedDirectoriesAndGeneratedFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        CompiledProject project = Single(Entry("net10.0", [Compile()], LinuxSdkDefaults()));

        AssertFullPathDirectories(project);
    }

    // #841: the MSBuildBinPath is a trust input (NetCoreRoot derives from it), so a backslash in it stays visible for the trust check.
    [Fact]
    public void OnUnix_AMsBuildBinPathWithABackslash_KeepsItInTheNetCoreRoot()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        CompiledProject project = Single(Entry("net10.0", [Compile()], Properties(("MSBuildBinPath", @"/opt/do\tnet/sdk/10.0.106"))));

        Assert.Equal(@"/opt/do\tnet/sdk/10.0.106", project.Properties["NetCoreRoot"]);
        Assert.Equal(string.Empty, project.Properties["Sy11aSdkDirVersion"]);
    }

    [Fact]
    public void GeneratedEditorConfigFile_ComesFromTheEditorConfigTasksFileName()
    {
        BuildEvidenceTask editorConfig = EditorConfig(Parameter("FileName", "obj/x/Custom.editorconfig"));

        CompiledProject project = Single(Entry("net10.0", [editorConfig, Compile()]));

        Assert.Equal("/work/App/obj/x/Custom.editorconfig", project.Properties["GeneratedMSBuildEditorConfigFile"]);
    }

    [Fact]
    public void UnrecordedPaths_AreEmptyStrings()
    {
        CompiledProject project = Single(Entry("net10.0", [Compile()]));

        Assert.Equal(string.Empty, project.Properties["Sy11aGeneratedCodeConfigFile"]);
        Assert.Equal(string.Empty, project.Properties["BaseIntermediateOutputPath"]);
        Assert.Equal(string.Empty, project.Properties["BaseOutputPath"]);
        Assert.Empty(project.IntermediateDirectories);
        Assert.Empty(project.OutputDirectories);
    }
}
