using Sy11a.Gate;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #867 at intake: the Analyzers, AdditionalFiles, config and MSBuildBinPath spellings go through the trust-path rule (collapsed
/// where no link precedes a `.`/`..`, kept raw otherwise); every other item kind and the output directories collapse as before.
/// </summary>
public sealed class BuildEvidenceProjectsTrustPathTests : IDisposable
{
    private const string NetAnalyzers = "Microsoft.CodeAnalysis.NetAnalyzers.dll";

    private readonly LinkedTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private string AppDirectory => _tree.At("App");

    // The shared harness (BuildEvidenceHarness) records the project and builds the lint's project from
    // that record; this wrapper keeps the trust-path tests' own arguments.
    private CompiledProject Single(
        BuildEvidenceTaskParameter[] inputs,
        (string Name, string Value)[]? more = null,
        IReadOnlyDictionary<string, string>? hashes = null,
        bool liveLogger = false,
        IReadOnlyDictionary<string, bool>? agreement = null,
        bool? binPathAgrees = null) =>
        BuildEvidenceHarness.Single(AppDirectory + "/App.csproj", AppDirectory, inputs, liveLogger, agreement, hashes, more, binPathAgrees);

    // A link before a `..`: <root>/link -> <root>/real/sub, so `link/..` is <root>/real, not <root>.
    private string Linked(string tail)
    {
        _ = _tree.Dir("real/sub");
        _ = _tree.Link("link", _tree.At("real/sub"));
        return _tree.At("link/" + tail);
    }

    [Fact]
    public void OnUnix_TheSdksOwnDotDotSpellingOfNetAnalyzers_CollapsesAtIntake()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("sdk/Sdks/Microsoft.NET.Sdk/targets");
        string spelled = _tree.At("sdk/Sdks/Microsoft.NET.Sdk/targets/../analyzers/" + NetAnalyzers);

        CompiledProject project = Single([Parameter("Analyzers", spelled)]);

        Assert.Equal([_tree.At("sdk/Sdks/Microsoft.NET.Sdk/analyzers/" + NetAnalyzers)], project.Analyzers);
    }

    [Fact]
    public void OnUnix_APackagesDotDotIdiomWithoutLinks_CollapsesForAnalyzersAndAdditionalFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("pkg/buildTransitive");

        CompiledProject project = Single(
        [
            Parameter("Analyzers", _tree.At("pkg/buildTransitive/../analyzers/X.dll")),
            Parameter("AdditionalFiles", _tree.At("pkg/buildTransitive/../lists/small.txt")),
        ]);

        Assert.Equal([_tree.At("pkg/analyzers/X.dll")], project.Analyzers);
        Assert.Equal([_tree.At("pkg/lists/small.txt")], project.AdditionalFiles);
    }

    [Fact]
    public void OnUnix_ALinkBeforeTheDotDot_KeepsTheRawSpellingForAnalyzersAndAdditionalFiles()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string analyzer = Linked("../analyzers/X.dll");
        string list = _tree.At("link/../lists/small.txt");

        CompiledProject project = Single([Parameter("Analyzers", analyzer), Parameter("AdditionalFiles", list)]);

        Assert.Equal([analyzer], project.Analyzers);
        Assert.Equal([list], project.AdditionalFiles);
    }

    [Fact]
    public void OnUnix_ALinkOnlyBeforeTheSecondDotDot_KeepsTheRawSpelling()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("real/sub");
        _ = _tree.Dir("a");
        _ = _tree.Dir("b");
        _ = _tree.Link("b/link", _tree.At("real/sub"));
        string analyzer = _tree.At("a/../b/link/../X.dll");

        CompiledProject project = Single([Parameter("Analyzers", analyzer)]);

        Assert.Equal([analyzer], project.Analyzers);
    }

    [Fact]
    public void OnUnix_AnUnresolvablePrefix_KeepsTheRawSpelling()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string analyzer = _tree.Cycle("loop") + "/../X.dll";

        CompiledProject project = Single([Parameter("Analyzers", analyzer)]);

        Assert.Equal([analyzer], project.Analyzers);
    }

    [Fact]
    public void OnUnix_ADotDotWhosePrefixDoesNotExist_KeepsTheRawSpelling()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string analyzer = _tree.At("missing/../X.dll");
        string config = _tree.At("missing/../a.globalconfig");

        CompiledProject project = Single([Parameter("Analyzers", analyzer), Parameter("AnalyzerConfigFiles", config)]);

        Assert.False(Directory.Exists(_tree.At("missing")));
        Assert.Equal([analyzer], project.Analyzers);
        Assert.Equal([_tree.At("a.globalconfig")], project.ConfigFiles);
        Assert.Equal(config, project.RawConfigSpellings[_tree.At("a.globalconfig")]);
    }

    // Not trust fields: a linked Compile file and an output directory spelled `../artifacts` collapse whatever precedes the `..`.
    [Fact]
    public void OnUnix_ALinkedCompileFileAndAnArtifactsOutputDirectory_CollapseAtIntake()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string source = Linked("../Shared/X.cs");

        CompiledProject project = Single(
            [Parameter("Sources", source)],
            [("OutDir", _tree.At("link/../artifacts/bin/Debug/net10.0/")), ("IntermediateOutputPath", AppDirectory + "/../artifacts/obj/")]);

        Assert.Equal([_tree.At("Shared/X.cs")], project.CompileFiles);
        Assert.Equal([_tree.At("artifacts/bin/Debug/net10.0/")], project.OutputDirectories);
        Assert.Equal([_tree.At("artifacts/obj/")], project.IntermediateDirectories);
    }

    [Fact]
    public void OnUnix_ConfigFilesAlwaysCollapse_AndRawConfigSpellingsHoldOnlyTheKeptOnes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("pkg/sub");
        string linked = Linked("../pkg/a.globalconfig");
        string clean = _tree.At("pkg/sub/../b.globalconfig");

        CompiledProject project = Single([Parameter("AnalyzerConfigFiles", linked, clean, _tree.At("pkg/c.globalconfig"))]);

        Assert.Equal([_tree.At("pkg/a.globalconfig"), _tree.At("pkg/b.globalconfig"), _tree.At("pkg/c.globalconfig")], project.ConfigFiles);
        KeyValuePair<string, string> raw = Assert.Single(project.RawConfigSpellings);
        Assert.Equal(_tree.At("pkg/a.globalconfig"), raw.Key);
        Assert.Equal(linked, raw.Value);
    }

    [Fact]
    public void OnUnix_RawConfigSpellings_AreEmpty_WhenNoLinkPrecedesADotSegment()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("pkg/sub");

        CompiledProject project = Single([Parameter("AnalyzerConfigFiles", _tree.At("pkg/sub/../b.globalconfig"))]);

        Assert.Equal([_tree.At("pkg/b.globalconfig")], project.ConfigFiles);
        Assert.Empty(project.RawConfigSpellings);
    }

    [Fact]
    public void OnUnix_InputFileHashes_HoldTheKeptRawSpellingBesideTheCollapsedOne_OnlyWhenItWasKept()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string linked = Linked("../lists/small.txt");
        _ = _tree.Dir("pkg/sub");
        string clean = _tree.At("pkg/sub/../big.txt");
        Dictionary<string, string> hashes = new(StringComparer.Ordinal) { [linked] = "aa", [clean] = "bb" };

        CompiledProject project = Single([Parameter("AdditionalFiles", linked, clean)], hashes: hashes);

        Assert.Equal(
            new[] { linked, _tree.At("lists/small.txt"), _tree.At("pkg/big.txt") }.Order(StringComparer.Ordinal),
            project.InputFileHashes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("aa", project.InputFileHashes[linked]);
        Assert.Equal("aa", project.InputFileHashes[_tree.At("lists/small.txt")]);
        Assert.Equal("bb", project.InputFileHashes[_tree.At("pkg/big.txt")]);
        Assert.Equal("bb", project.InputFileHashes[project.AdditionalFiles[1]]);
    }

    [Fact]
    public void OnUnix_AMsBuildBinPathWithoutLinks_CollapsesIntoTheNetCoreRoot()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("x");

        CompiledProject project = Single([], [("MSBuildBinPath", _tree.At("x/../dotnet/sdk/10.0.106"))]);

        Assert.Equal(_tree.At("dotnet/"), project.Properties["NetCoreRoot"]);
        Assert.Equal("10.0.106", project.Properties["Sy11aSdkDirVersion"]);
    }

    [Fact]
    public void OnUnix_AMsBuildBinPathWithALinkBeforeADotDot_FailsClosed_TheRawPathIsTheNetCoreRootAndTheSdkVersionIsEmpty()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string binPath = Linked("../dotnet/sdk/10.0.106");

        CompiledProject project = Single([], [("MSBuildBinPath", binPath), ("NetCoreRoot", "/evil/"), ("Sy11aSdkDirVersion", "1.0.0")]);

        Assert.Equal(binPath, project.Properties["NetCoreRoot"]);
        Assert.Equal(string.Empty, project.Properties["Sy11aSdkDirVersion"]);
    }

    // #923: what the build logger recorded for one spec - no dictionary, a dictionary without the spec, false, or true.
    private static IReadOnlyDictionary<string, bool>? Recorded(string answer, string spec)
    {
        return answer switch
        {
            "null" => null,
            "missing" => new Dictionary<string, bool>(StringComparer.Ordinal) { ["/other/../spec"] = true },
            "false" => new Dictionary<string, bool>(StringComparer.Ordinal) { [spec] = false },
            _ => new Dictionary<string, bool>(StringComparer.Ordinal) { [spec] = true },
        };
    }

    // Gate mode decides from the record alone. The prefix here is a plain directory, so a disk probe would agree: only a
    // recorded `true` may collapse, and a missing entry, a null dictionary or `false` keeps the raw spelling.
    [Theory]
    [InlineData("Analyzers", "null", false)]
    [InlineData("Analyzers", "missing", false)]
    [InlineData("Analyzers", "false", false)]
    [InlineData("Analyzers", "true", true)]
    [InlineData("AdditionalFiles", "null", false)]
    [InlineData("AdditionalFiles", "missing", false)]
    [InlineData("AdditionalFiles", "false", false)]
    [InlineData("AdditionalFiles", "true", true)]
    public void OnUnix_GateMode_ADotDotSpecIsCollapsedOnlyByARecordedTrue_EvenWhenThePrefixHasNoLink(string parameter, string answer, bool collapsed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("pkg/sub");
        string spelled = _tree.At("pkg/sub/../X.dll");

        CompiledProject project = Single([Parameter(parameter, spelled)], liveLogger: true, agreement: Recorded(answer, spelled));

        IReadOnlyList<string> kept = parameter is "Analyzers" ? project.Analyzers : project.AdditionalFiles;
        Assert.Equal([collapsed ? _tree.At("pkg/X.dll") : spelled], kept);
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("missing", false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void OnUnix_GateMode_ConfigFilesAlwaysCollapse_AndTheRawSpellingIsKeptUnlessTheRecordSaysTrue(string answer, bool collapsed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("pkg/sub");
        string spelled = _tree.At("pkg/sub/../a.globalconfig");

        CompiledProject project = Single([Parameter("AnalyzerConfigFiles", spelled)], liveLogger: true, agreement: Recorded(answer, spelled));

        Assert.Equal([_tree.At("pkg/a.globalconfig")], project.ConfigFiles);
        Assert.Equal(collapsed, project.RawConfigSpellings.Count is 0);
        Assert.True(collapsed || project.RawConfigSpellings[_tree.At("pkg/a.globalconfig")] == spelled);
    }

    // The record decides, not the disk: a real link before the `..` collapses when the build recorded true.
    [Fact]
    public void OnUnix_GateMode_ALinkBeforeTheDotDot_CollapsesWhenTheRecordSaysTrue_AndStaysRawWhenItSaysFalse()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string spelled = Linked("../analyzers/X.dll");

        CompiledProject recordedTrue = Single([Parameter("Analyzers", spelled)], liveLogger: true, agreement: Recorded("true", spelled));
        CompiledProject recordedFalse = Single([Parameter("Analyzers", spelled)], liveLogger: true, agreement: Recorded("false", spelled));

        Assert.Equal([_tree.At("analyzers/X.dll")], recordedTrue.Analyzers);
        Assert.Equal([spelled], recordedFalse.Analyzers);
    }

    // #923: a relative spec with an empty project directory keeps the raw spelling, whatever the record says: the
    // recorded answer judged the spec joined with the build-time project directory, and with no project directory the
    // collapse would resolve against the lint's current directory - a path the record never judged.
    [Fact]
    public void OnUnix_GateMode_ARelativeSpecWithAnEmptyProjectDirectory_KeepsTheRawSpelling_EvenWhenTheRecordSaysTrue()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        const string spelled = "../pkg/a.dll";

        CompiledProject kept = Single([Parameter("Analyzers", spelled)], [("MSBuildProjectDirectory", string.Empty)], liveLogger: true, agreement: Recorded("true", spelled));
        CompiledProject collapsed = Single([Parameter("Analyzers", spelled)], liveLogger: true, agreement: Recorded("true", spelled));

        Assert.Equal([spelled], kept.Analyzers);
        Assert.Equal([_tree.At("pkg/a.dll")], collapsed.Analyzers);
    }

    [Fact]
    public void OnUnix_GateMode_ASpecWithoutADotSegmentNeedsNoEntry_AndCollapsesLikeNormalize()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string spelled = _tree.At("pkg/X.dll");

        CompiledProject project = Single([Parameter("Analyzers", spelled)], liveLogger: true, agreement: null);

        Assert.Equal([BuildEvidencePaths.Normalize(spelled)], project.Analyzers);
    }

    // msbuild mode ignores a record and probes the disk, whatever the file says.
    [Fact]
    public void OnUnix_MsbuildMode_ProbesTheDisk_AndIgnoresTheRecord()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string linked = Linked("../analyzers/X.dll");
        _ = _tree.Dir("pkg/sub");
        string plain = _tree.At("pkg/sub/../Y.dll");
        Dictionary<string, bool> record = new(StringComparer.Ordinal) { [linked] = true, [plain] = false };

        CompiledProject project = Single([Parameter("Analyzers", linked, plain)], liveLogger: false, agreement: record);

        Assert.Equal([linked, _tree.At("pkg/Y.dll")], project.Analyzers);
    }

    [Fact]
    public void OnUnix_GateMode_TheHashKeyFollowsTheSameRecordedDecisionAsTheItem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("pkg/sub");
        string spelled = _tree.At("pkg/sub/../big.txt");
        Dictionary<string, string> hashes = new(StringComparer.Ordinal) { [spelled] = "bb" };

        CompiledProject kept = Single([Parameter("AdditionalFiles", spelled)], hashes: hashes, liveLogger: true, agreement: Recorded("false", spelled));
        CompiledProject collapsed = Single([Parameter("AdditionalFiles", spelled)], hashes: hashes, liveLogger: true, agreement: Recorded("true", spelled));

        Assert.Equal([spelled], kept.AdditionalFiles);
        Assert.Equal("bb", kept.InputFileHashes[spelled]);
        Assert.Equal([_tree.At("pkg/big.txt")], collapsed.AdditionalFiles);
        Assert.False(collapsed.InputFileHashes.ContainsKey(spelled));
    }

    // MSBuildBinPath in gate mode: only the recorded MsBuildBinPathAgrees may collapse it into the NetCoreRoot.
    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void OnUnix_GateMode_AMsBuildBinPath_CollapsesOnlyWhenTheRecordedAnswerIsTrue(bool? recorded, bool collapsed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("x");
        string binPath = _tree.At("x/../dotnet/sdk/10.0.106");

        CompiledProject project = Single([], [("MSBuildBinPath", binPath)], liveLogger: true, binPathAgrees: recorded);

        Assert.Equal(collapsed ? _tree.At("dotnet/") : binPath, project.Properties["NetCoreRoot"]);
        Assert.Equal(collapsed ? "10.0.106" : string.Empty, project.Properties["Sy11aSdkDirVersion"]);
    }

    [Fact]
    public void OnUnix_GateMode_AMsBuildBinPathBehindALink_CollapsesWhenRecordedTrue_AndMsbuildModeStillProbes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string binPath = Linked("../dotnet/sdk/10.0.106");

        CompiledProject recorded = Single([], [("MSBuildBinPath", binPath)], liveLogger: true, binPathAgrees: true);
        CompiledProject probed = Single([], [("MSBuildBinPath", binPath)], liveLogger: false, binPathAgrees: true);

        Assert.Equal(_tree.At("dotnet/"), recorded.Properties["NetCoreRoot"]);
        Assert.Equal(binPath, probed.Properties["NetCoreRoot"]);
    }

    // The lint joins a relative MSBuildBinPath with the project directory before it collapses it.
    [Fact]
    public void OnUnix_GateMode_ARelativeMsBuildBinPath_IsJoinedWithTheProjectDirectory_WhenRecordedTrue()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("App");

        CompiledProject project = Single([], [("MSBuildBinPath", "../dotnet/sdk/10.0.106")], liveLogger: true, binPathAgrees: true);

        Assert.Equal(_tree.At("dotnet/"), project.Properties["NetCoreRoot"]);
    }
}
