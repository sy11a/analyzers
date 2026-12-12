using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Xml.Linq;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// What profile mode writes into the run directory before the build (0006 R-020, R-021, R-023, R-060, R-070): the
/// globalconfig that silences the arch-owned rules and the props file the inject targets import.
/// </summary>
public sealed class InjectFileWriterTests : IDisposable
{
    private const string Meziantou = "meziantou.analyzer";
    private const string NotThePinnedVersion = "3.0.291";

    private static readonly string[] _versionedAnalyzers =
    [
        "analyzers/dotnet/roslyn4.8/cs/Meziantou.Analyzer.dll",
        "analyzers/dotnet/roslyn4.14/cs/Meziantou.Analyzer.dll",
        "analyzers/dotnet/cs/Meziantou.Analyzer.dll",
        "analyzers/dotnet/vb/Meziantou.Analyzer.VisualBasic.dll",
        "analyzers/dotnet/cs/de/Meziantou.Analyzer.resources.dll",
        "analyzers/dotnet/roslyn4.8/vb/Meziantou.Analyzer.VisualBasic.dll",
    ];

    private readonly InjectLayout _layout = new();

    public void Dispose() => _layout.Dispose();

    private InjectFileWriter.WriteResult WriteWithSy11aAndMeziantou()
    {
        _ = _layout.AddSy11aPackage();
        _ = _layout.AddPackage(Meziantou, NotThePinnedVersion, _versionedAnalyzers, []);
        return InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);
    }

    private InjectFileWriter.WriteResult WriteExpectingProblem(string id)
    {
        InjectFileWriter.WriteResult result = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);

        Assert.True(result.Failed);
        Assert.Equal(id, result.Problem!.Id);
        Assert.Null(result.PropsHash);
        return result;
    }

    private InjectFileWriter.WriteResult WriteBannedSymbolsExpectingWorkspaceProblem(byte[] bytes, int line)
    {
        _ = WriteWorkspaceBannedSymbols(bytes);
        _ = _layout.AddSy11aPackage();

        InjectFileWriter.WriteResult result = WriteExpectingProblem("SY-WORKSPACE");

        Assert.Contains("BannedSymbols.txt line " + line.ToString(System.Globalization.CultureInfo.InvariantCulture) + ": ", result.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(result.PropsPath);
        Assert.Null(result.GlobalConfigPath);
        Assert.Null(result.BannedSymbolsCopyPath);
        Assert.Null(result.BannedSymbolsCopyHash);
        Assert.Equal([_layout.PolicyRoot], Directory.GetFileSystemEntries(_layout.TempRoot), StringComparer.Ordinal);
        return result;
    }

    private static XElement Load(string path) => XDocument.Load(path).Root!;

    private static string PropertyValue(XElement project, string name) =>
        project.Elements("PropertyGroup").Elements().Single(e => string.Equals(e.Name.LocalName, name, StringComparison.Ordinal)).Value;

    private static bool HasProperty(XElement project, string name) =>
        project.Elements("PropertyGroup").Elements().Any(e => string.Equals(e.Name.LocalName, name, StringComparison.Ordinal));

    private static XElement SelectionTarget(XElement project) =>
        project.Elements("Target").Single(t => string.Equals((string?)t.Attribute("Name"), "_Sy11aInjectSelectAnalyzers", StringComparison.Ordinal));

    private static List<XElement> ItemGroups(XElement project) => [.. SelectionTarget(project).Elements("ItemGroup").Where(g => g.Attribute("Condition") is not null)];

    private static string[] Includes(XElement group) => [.. group.Elements("_Sy11aInjectSelected").Select(e => (string)e.Attribute("Include")!)];

    // ---- the globalconfig (R-060) ----

    [Fact]
    public void GlobalConfig_IsGlobalAtLevel300_WithExactlyOneNoneLinePerArchOwnedId()
    {
        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();

        Assert.False(result.Failed);
        Assert.Equal(Path.Combine(_layout.TempRoot, "sy11a.inject.globalconfig"), result.GlobalConfigPath);
        string[] lines = File.ReadAllLines(result.GlobalConfigPath!);
        Assert.Contains("is_global = true", lines, StringComparer.Ordinal);
        Assert.Contains("global_level = 300", lines, StringComparer.Ordinal);
        string[] severityLines = [.. lines.Where(l => l.StartsWith("dotnet_diagnostic.", StringComparison.Ordinal))];
        Assert.Equal([.. ProfileRuleOwnership.ArchOwnedIds.Select(id => $"dotnet_diagnostic.{id}.severity = none")], severityLines);
        Assert.Equal(ProfileRuleOwnership.ArchOwnedIds.Count, severityLines.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("SYA0003")]
    [InlineData("SYA0004")]
    [InlineData("SYA0105")]
    [InlineData("SYA0106")]
    [InlineData("SYA0901")]
    public void GlobalConfig_HasNoLineForABuildTimeId_ThatLintKeeps(string id)
    {
        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();

        Assert.DoesNotContain(id, File.ReadAllText(result.GlobalConfigPath!), StringComparison.Ordinal);
        Assert.DoesNotContain(id, ProfileRuleOwnership.ArchOwnedIds, StringComparer.Ordinal);
    }

    // #1369: the props the build imports carry their writer's hash too, so the gate can check them right before the build.
    [Fact]
    public void PropsHash_IsTheLowercaseSha256OfThePropsFileWritten()
    {
        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();

        string expected = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(result.PropsPath!))).ToLowerInvariant();
        Assert.Equal(expected, result.PropsHash);
    }

    [Fact]
    public void ReturnedHash_IsTheLowercaseSha256OfTheExactBytesWritten()
    {
        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();

        string expected = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(result.GlobalConfigPath!))).ToLowerInvariant();
        Assert.Equal(expected, result.GlobalConfigHash);
        Assert.NotEqual((byte)0xEF, File.ReadAllBytes(result.GlobalConfigPath!)[0]);
    }

    // The sandbox binds <tempRoot>/profile/ read-only in profile mode, named or not, so the writer always creates it.
    [Fact]
    public void Write_AlwaysCreatesTheEmptyProfileDirectory_WhenNoProfileIsNamed()
    {
        _ = WriteWithSy11aAndMeziantou();

        string profileDirectory = Path.Combine(_layout.TempRoot, "profile");
        Assert.True(Directory.Exists(profileDirectory));
        Assert.Empty(Directory.GetFileSystemEntries(profileDirectory));
    }

    // ---- the props file: path properties (R-020, R-070) ----

    [Fact]
    public void Props_IsWellFormedXml_WithTheFourPathProperties()
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        InjectFileWriter.WriteResult result = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);

        XElement project = Load(result.PropsPath!);

        Assert.Equal(Path.Combine(_layout.TempRoot, "sy11a.inject.props"), result.PropsPath);
        Assert.Equal(sy11a.BuildTransitiveFiles[0], PropertyValue(project, "Sy11aInjectPolicyProps"));
        Assert.Equal(sy11a.BuildTransitiveFiles[1], PropertyValue(project, "Sy11aInjectPolicyTargets"));
        Assert.Equal(result.DemotedMainConfigPath, PropertyValue(project, "Sy11aInjectPolicyGlobalConfig"));
        Assert.Equal(result.DemotedTestProjectsConfigPath, PropertyValue(project, "Sy11aInjectPolicyTestProjectsGlobalConfig"));
        Assert.Equal(result.GlobalConfigPath, PropertyValue(project, "Sy11aInjectGlobalConfig"));
    }

    [Fact]
    public void Props_SetsTheProfileModeSignal_AndMakesItVisibleToTheCompiler()
    {
        XElement project = Load(WriteWithSy11aAndMeziantou().PropsPath!);

        Assert.Equal("true", PropertyValue(project, "Sy11aProfileMode"));
        XElement visible = Assert.Single(project.Elements("ItemGroup").Elements("CompilerVisibleProperty"));
        Assert.Equal("Sy11aProfileMode", (string?)visible.Attribute("Include"));
    }

    private const string BannedConsole = "M:System.Console.WriteLine(System.String);use a logger\n";

    private string HouseRulesCopy => Path.Combine(_layout.TempRoot, "house-rules", "BannedSymbols.txt");

    private string WriteWorkspaceBannedSymbols(byte[] bytes)
    {
        string path = Path.Combine(_layout.Workspace, "BannedSymbols.txt");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Props_NamesTheHouseRulesCopy_NotTheWorkspaceFile_WhenTheWorkspaceHasOne()
    {
        string workspaceFile = WriteWorkspaceBannedSymbols(System.Text.Encoding.UTF8.GetBytes(BannedConsole));

        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();
        XElement project = Load(result.PropsPath!);

        Assert.Equal(HouseRulesCopy, PropertyValue(project, "Sy11aInjectBannedSymbols"));
        Assert.NotEqual(workspaceFile, PropertyValue(project, "Sy11aInjectBannedSymbols"), StringComparer.Ordinal);
        Assert.Equal(HouseRulesCopy, result.BannedSymbolsCopyPath);
    }

    [Fact]
    public void TheCopy_IsByteForByteTheWorkspaceFile_AndItsHashIsTheLowercaseSha256()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("// rules\r\n" + BannedConsole.TrimEnd() + "\r\n\r\n")];
        _ = WriteWorkspaceBannedSymbols(bytes);

        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();

        Assert.False(result.Failed);
        Assert.Equal(bytes, File.ReadAllBytes(HouseRulesCopy));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), result.BannedSymbolsCopyHash);
    }

    [Fact]
    public void TheCopy_IsNotUnderThePolicyDirectory_AndNotUnderTheDemotedOnes()
    {
        _ = WriteWorkspaceBannedSymbols(System.Text.Encoding.UTF8.GetBytes(BannedConsole));

        _ = WriteWithSy11aAndMeziantou();

        Assert.True(File.Exists(HouseRulesCopy));
        Assert.Empty(Directory.EnumerateFiles(_layout.PolicyRoot, "BannedSymbols.txt", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_layout.TempRoot, "demoted"), "BannedSymbols.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public void TheWorkspaceFile_IsLeftUntouched()
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(BannedConsole);
        string workspaceFile = WriteWorkspaceBannedSymbols(bytes);

        _ = WriteWithSy11aAndMeziantou();

        Assert.Equal(bytes, File.ReadAllBytes(workspaceFile));
    }

    // Issue #478: the copy is read-only for everyone on Unix, which the msbuild-mode scan checks.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void TheCopy_IsReadOnlyForEveryone_OnUnix()
    {
        _ = WriteWorkspaceBannedSymbols(System.Text.Encoding.UTF8.GetBytes(BannedConsole));

        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();

        Assert.False(result.Failed);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead, File.GetUnixFileMode(HouseRulesCopy));
    }

    // Issue #478: the writer deletes an existing read-only copy first, so a second write in the same run succeeds and
    // leaves the new bytes, read-only again.
    [Fact]
    public void ASecondWrite_ReplacesTheReadOnlyCopy_WithTheNewBytes()
    {
        _ = WriteWorkspaceBannedSymbols(System.Text.Encoding.UTF8.GetBytes(BannedConsole));
        InjectFileWriter.WriteResult first = WriteWithSy11aAndMeziantou();
        Assert.False(first.Failed);
        byte[] second = System.Text.Encoding.UTF8.GetBytes("T:System.Console;no console\n");
        _ = WriteWorkspaceBannedSymbols(second);

        InjectFileWriter.WriteResult result = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);

        Assert.False(result.Failed);
        Assert.Equal(second, File.ReadAllBytes(HouseRulesCopy));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(second)).ToLowerInvariant(), result.BannedSymbolsCopyHash);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead, File.GetUnixFileMode(HouseRulesCopy));
    }

    [Fact]
    public void WithoutAWorkspaceFile_ThereIsNoCopyNoHashNoPropertyAndNoDirectory()
    {
        InjectFileWriter.WriteResult result = WriteWithSy11aAndMeziantou();

        Assert.False(result.Failed);
        Assert.Null(result.BannedSymbolsCopyPath);
        Assert.Null(result.BannedSymbolsCopyHash);
        Assert.False(HasProperty(Load(result.PropsPath!), "Sy11aInjectBannedSymbols"));
        Assert.False(Directory.Exists(Path.Combine(_layout.TempRoot, "house-rules")));
    }

    [Theory]
    [InlineData("M:A.B;ok\nM:A.C\n", 2, "no message")]
    [InlineData("// c\n\nM:A.B;\n", 3, "no message")]
    [InlineData("A.B;ok\n", 1, "documentation comment ID")]
    [InlineData("M:;ok\n", 1, "documentation comment ID")]
    public void ABadLine_FailsWithSyWorkspaceNamingTheLine_AndWritesNothing(string content, int line, string reason)
    {
        InjectFileWriter.WriteResult result = WriteBannedSymbolsExpectingWorkspaceProblem(System.Text.Encoding.UTF8.GetBytes(content), line);

        Assert.Contains(reason, result.Problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidUtf8_FailsWithSyWorkspaceNamingTheLine_AndWritesNothing() =>
        _ = WriteBannedSymbolsExpectingWorkspaceProblem([.. System.Text.Encoding.UTF8.GetBytes(BannedConsole + "// x\n// "), 0xFF, 0x0A], 3);

    [Fact]
    public void Props_NamesNoBannedSymbolsFile_WhenTheWorkspaceHasNone()
    {
        XElement project = Load(WriteWithSy11aAndMeziantou().PropsPath!);

        Assert.False(HasProperty(project, "Sy11aInjectBannedSymbols"));
    }

    [Fact]
    public void Props_IgnoresABannedSymbolsFileInTheRepository()
    {
        File.WriteAllText(Path.Combine(_layout.Repository, "BannedSymbols.txt"), "M:System.Console.WriteLine(System.String);use a logger\n");

        XElement project = Load(WriteWithSy11aAndMeziantou().PropsPath!);

        Assert.False(HasProperty(project, "Sy11aInjectBannedSymbols"));
    }

    // ---- the props file: analyzer selection (R-023) ----

    [Fact]
    public void Props_HasOneItemGroupPerVersionedFolderAndOneForTheUnversionedSet()
    {
        _ = WriteWithSy11aAndMeziantou();
        XElement project = Load(Path.Combine(_layout.TempRoot, "sy11a.inject.props"));

        List<XElement> groups = ItemGroups(project);

        // sy11a.analyzers has only an unversioned set (one group); meziantou has 4.14, 4.8 and the unversioned set.
        Assert.Equal(4, groups.Count);
        string[] conditions = [.. groups.Select(g => (string)g.Attribute("Condition")!)];
        _ = Assert.Single(conditions, c => string.Equals(c, "'$(Language)' == 'C#'", StringComparison.Ordinal));
        string versionedFor414 = Assert.Single(conditions, c => c.Contains("'$(_Sy11aInjectApi)' != ''", StringComparison.Ordinal) && !c.Contains("And !", StringComparison.Ordinal));
        Assert.EndsWith("VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '4.14'))", versionedFor414, StringComparison.Ordinal);
        string versionedFor48 = Assert.Single(conditions, c => c.Contains("And !", StringComparison.Ordinal) && c.Contains("'4.8'", StringComparison.Ordinal) && c.Contains("'4.14'", StringComparison.Ordinal));
        Assert.EndsWith("VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '4.8'))", versionedFor48, StringComparison.Ordinal);
        string unversioned = Assert.Single(conditions, c => c.Contains("== ''", StringComparison.Ordinal) && c.Contains(" Or ", StringComparison.Ordinal));
        Assert.Equal(InjectFileWriter.BuildUnversionedCondition([new Version(4, 14), new Version(4, 8)]), unversioned);
    }

    [Fact]
    public void Props_ListsOnlyCSharpAnalyzerDlls_NeverVisualBasicOrResources()
    {
        _ = WriteWithSy11aAndMeziantou();
        XElement project = Load(Path.Combine(_layout.TempRoot, "sy11a.inject.props"));

        string[] included = [.. ItemGroups(project).SelectMany(g => Includes(g))];

        Assert.DoesNotContain(included, p => p.Contains("VisualBasic", StringComparison.Ordinal));
        Assert.DoesNotContain(included, p => p.EndsWith(".resources.dll", StringComparison.Ordinal));
        Assert.DoesNotContain(included, p => p.Contains("/vb/", StringComparison.Ordinal));
        Assert.Equal(5, included.Length);
        Assert.Equal(3, included.Count(p => p.Contains(Meziantou, StringComparison.Ordinal)));
    }

    [Fact]
    public void Props_ForAPackageWithoutVersionedFolders_UsesJustTheCSharpCheck()
    {
        _ = WriteWithSy11aAndMeziantou();
        XElement project = Load(Path.Combine(_layout.TempRoot, "sy11a.inject.props"));

        XElement group = ItemGroups(project).Single(g => Includes(g).Any(p => p.Contains("Sy11a.Analyzers.Policy.dll", StringComparison.Ordinal)));

        Assert.Equal("'$(Language)' == 'C#'", (string)group.Attribute("Condition")!);
        Assert.Equal(2, Includes(group).Length);
    }

    [Fact]
    public void Props_ForAPackageWithVersionedFolders_UsesTheEmptyApiOrBelowLowestFormForTheUnversionedSet()
    {
        _ = WriteWithSy11aAndMeziantou();
        XElement project = Load(Path.Combine(_layout.TempRoot, "sy11a.inject.props"));

        XElement group = ItemGroups(project).Single(g => Includes(g).Any(p => p.EndsWith("/analyzers/dotnet/cs/Meziantou.Analyzer.dll", StringComparison.Ordinal)));

        Assert.Equal(
            "'$(Language)' == 'C#' And ('$(_Sy11aInjectApi)' == '' Or !$([MSBuild]::VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '4.8')))",
            (string)group.Attribute("Condition")!);
    }

    [Theory]
    [InlineData("5.0", "roslyn4.14/cs")]
    [InlineData("4.14", "roslyn4.14/cs")]
    [InlineData("4.10", "roslyn4.8/cs")]
    [InlineData("4.8", "roslyn4.8/cs")]
    [InlineData("4.0", "cs")]
    [InlineData("", "cs")]
    public async Task MsBuild_SelectsTheHighestVersionedFolderTheCompilerApiQualifiesFor_ElseTheUnversionedSetAsync(string api, string expectedFolder)
    {
        _ = WriteWithSy11aAndMeziantou();
        string compilerApiVersion = api.Length is 0 ? string.Empty : "roslyn" + api;

        MsBuildProbe.Outcome outcome = await MsBuildProbe.EvaluateAsync(Path.Combine(_layout.TempRoot, "sy11a.inject.props"), compilerApiVersion);

        string[] meziantou = [.. outcome.SelectedPaths.Where(p => p.Contains(Meziantou, StringComparison.Ordinal))];
        string expected = Path.Combine(_layout.PolicyRoot, Meziantou, NotThePinnedVersion, "analyzers", "dotnet", expectedFolder.Replace('/', Path.DirectorySeparatorChar), "Meziantou.Analyzer.dll");
        Assert.Equal([expected], meziantou);
        // The package with an unversioned set only always contributes it.
        Assert.Equal(2, outcome.SelectedPaths.Count(p => p.Contains(InjectLayout.Sy11aId, StringComparison.Ordinal)));
    }

    // ---- escaping (R-023): a path with MSBuild-special characters is read back unchanged ----

    [Fact]
    public async Task MsBuild_ReadsBackPathsWithSpecialCharactersUnchangedAsync()
    {
        using InjectLayout special = new("sy11a-inject-a;b$c@d%e'f-");
        _ = special.AddSy11aPackage();
        string banned = Path.Combine(special.Workspace, "BannedSymbols.txt");
        await File.WriteAllTextAsync(banned, "M:System.Console.WriteLine(System.String);x\n", TestContext.Current.CancellationToken);
        InjectFileWriter.WriteResult result = InjectFileWriter.Write(special.TempRoot, special.Resolution, special.Workspace);
        Assert.False(result.Failed);

        MsBuildProbe.Outcome outcome = await MsBuildProbe.EvaluateAsync(
            result.PropsPath!,
            string.Empty,
            "Sy11aInjectPolicyProps",
            "Sy11aInjectPolicyTargets",
            "Sy11aInjectPolicyGlobalConfig",
            "Sy11aInjectPolicyTestProjectsGlobalConfig",
            "Sy11aInjectGlobalConfig",
            "Sy11aInjectBannedSymbols");

        Assert.Equal(special.Packages[0].BuildTransitiveFiles[0], outcome.Properties["Sy11aInjectPolicyProps"]);
        Assert.Equal(special.Packages[0].BuildTransitiveFiles[1], outcome.Properties["Sy11aInjectPolicyTargets"]);
        Assert.Equal(result.DemotedMainConfigPath, outcome.Properties["Sy11aInjectPolicyGlobalConfig"]);
        Assert.Equal(result.DemotedTestProjectsConfigPath, outcome.Properties["Sy11aInjectPolicyTestProjectsGlobalConfig"]);
        Assert.Equal(result.GlobalConfigPath, outcome.Properties["Sy11aInjectGlobalConfig"]);
        Assert.Equal(result.BannedSymbolsCopyPath, outcome.Properties["Sy11aInjectBannedSymbols"]);
        Assert.Equal(Path.Combine(special.TempRoot, "house-rules", "BannedSymbols.txt"), result.BannedSymbolsCopyPath);
        string[] expectedDlls = [.. special.Packages[0].AnalyzerDlls.Order(StringComparer.Ordinal)];
        string[] selectedDlls = [.. outcome.SelectedPaths.Order(StringComparer.Ordinal)];
        Assert.Equal(expectedDlls, selectedDlls);
    }

    // ---- the demoted copies (ruling "findings never stop the build") ----

    private static string Sha256Hex(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public void Write_WritesBothDemotedCopiesUnderTheDemotedFolder_WithTheirHashes()
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        File.WriteAllText(sy11a.BuildTransitiveFiles[2], "is_global = true\nglobal_level = 100\ndotnet_diagnostic.CA1822.severity = error\ndotnet_diagnostic.CA1062.severity = none\n");
        File.WriteAllText(sy11a.BuildTransitiveFiles[3], "is_global = true\nglobal_level = 200\ndotnet_diagnostic.RCS1090.severity = error\n");

        InjectFileWriter.WriteResult result = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);

        Assert.False(result.Failed);
        string demotedRoot = Path.Combine(_layout.TempRoot, "demoted");
        Assert.Equal(Path.Combine(demotedRoot, "Sy11a.Analyzers.globalconfig"), result.DemotedMainConfigPath);
        Assert.Equal(Path.Combine(demotedRoot, "Sy11a.Analyzers.TestProjects.globalconfig"), result.DemotedTestProjectsConfigPath);
        Assert.Equal(
            "is_global = true\nglobal_level = 100\ndotnet_diagnostic.CA1822.severity = warning\ndotnet_diagnostic.CA1062.severity = none\n",
            File.ReadAllText(result.DemotedMainConfigPath!));
        Assert.Equal(
            "is_global = true\nglobal_level = 200\ndotnet_diagnostic.RCS1090.severity = warning\n",
            File.ReadAllText(result.DemotedTestProjectsConfigPath!));
        Assert.Equal(Sha256Hex(result.DemotedMainConfigPath!), result.DemotedMainConfigHash);
        Assert.Equal(Sha256Hex(result.DemotedTestProjectsConfigPath!), result.DemotedTestProjectsConfigHash);
    }

    [Fact]
    public void Write_LeavesTheVerifiedOriginalsUntouched()
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        File.WriteAllText(sy11a.BuildTransitiveFiles[2], "dotnet_analyzer_diagnostic.severity = error\n");
        string before = Sha256Hex(sy11a.BuildTransitiveFiles[2]);

        _ = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);

        Assert.Equal(before, Sha256Hex(sy11a.BuildTransitiveFiles[2]));
    }

    // ---- a broken manifest writes nothing (SY-MANIFEST) ----

    [Fact]
    public void WithoutTheSy11aAnalyzersPackage_ReturnsAManifestProblemAndWritesNoFile()
    {
        _ = _layout.AddPackage(Meziantou, NotThePinnedVersion, _versionedAnalyzers, []);

        InjectFileWriter.WriteResult result = WriteExpectingProblem("SY-MANIFEST");

        Assert.Contains(InjectLayout.Sy11aId, result.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(result.PropsPath);
        Assert.Null(result.GlobalConfigPath);
        Assert.Empty(Directory.GetFiles(_layout.TempRoot));
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.props")]
    [InlineData("Sy11a.Analyzers.targets")]
    [InlineData("Sy11a.Analyzers.globalconfig")]
    [InlineData("Sy11a.Analyzers.TestProjects.globalconfig")]
    public void WithoutOneOfThePackagesBuildTransitiveFiles_ReturnsAManifestProblemAndWritesNoFile(string missing)
    {
        string[] present = [.. InjectLayout.Sy11aBuildTransitive.Where(f => !f.EndsWith("/" + missing, StringComparison.Ordinal))];
        _ = _layout.AddPackage(InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, present);

        InjectFileWriter.WriteResult result = WriteExpectingProblem("SY-MANIFEST");

        Assert.Contains(missing, result.Problem!.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_layout.TempRoot));
    }

    [Fact]
    public void PackageId_IsMatchedWithoutRegardToCase()
    {
        _ = _layout.AddPackage("Sy11a.Analyzers", InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);

        InjectFileWriter.WriteResult result = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);

        Assert.False(result.Failed);
    }
}
