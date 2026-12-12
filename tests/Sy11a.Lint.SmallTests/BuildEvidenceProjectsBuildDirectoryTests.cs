using Sy11a.Lint.Report;
using static Sy11a.Lint.SmallTests.BuildEvidenceHarness;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #963: the recorded trust answers are the build-time answers, and the logger judged them on the spec
/// joined with the build-time project directory (the directory of the recorded project path, as given).
/// The lint joins with the trimmed evaluated MSBuildProjectDirectory, so when the two differ - a project
/// directory whose name ends in whitespace, or an overridden property - gate mode fails closed: a
/// relative spec keeps its raw spelling instead of applying an answer the logger never gave for it.
/// </summary>
public sealed class BuildEvidenceProjectsBuildDirectoryTests : IDisposable
{
    private readonly LinkedTree _tree = new();

    public void Dispose() => _tree.Dispose();

    // The arrangement the two directory-guard facts share: a relative analyzer spec, a record that says
    // true for it, and the project path and the project directory the logger judged with.
    private static CompiledProject AnalyzersFor(string projectPath, string projectDirectory, string spelled) =>
        Single(projectPath, projectDirectory, [Parameter("Analyzers", spelled)], liveLogger: true, agreement: Agrees(spelled));

    // The build-time record: the logger answers true for the specs it judged.
    private static IReadOnlyDictionary<string, bool> Agrees(params string[] specs)
    {
        Dictionary<string, bool> agreement = [with(StringComparer.Ordinal)];
        foreach (string spec in specs)
        {
            agreement[spec] = true;
        }

        return agreement;
    }

    // The join directory is the one the logger judged with: the directory of the recorded project path.
    // Equal directories keep today's behavior - the recorded true collapses the relative spec.
    [Fact]
    public void OnUnix_GateMode_EqualDirectories_ARelativeSpecWithADotDot_CollapsesOnTheRecordedTrue()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string appDirectory = _tree.At("App");
        const string spelled = "pkg/sub/../X.dll";

        CompiledProject project = AnalyzersFor(appDirectory + "/App.csproj", appDirectory, spelled);

        Assert.Equal([appDirectory + "/pkg/X.dll"], project.Analyzers);
    }

    // The recorded property value ends in a space and the recorded project path names the same directory:
    // the logger judged the answers with the directory that holds the space, the lint joins with the
    // trimmed one. The two differ, so gate mode refuses to apply the answer.
    [Fact]
    public void OnUnix_GateMode_AWhitespaceDifferenceInTheProjectDirectory_KeepsTheRawSpelling_OnTheRecordedTrue()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string trimmedDirectory = _tree.At("repo");
        string recordedDirectory = trimmedDirectory + " ";
        const string spelled = "pkg/sub/../X.dll";

        CompiledProject project = AnalyzersFor(recordedDirectory + "/proj.csproj", recordedDirectory, spelled);

        Assert.Equal([trimmedDirectory + "/pkg/sub/../X.dll"], project.Analyzers);
    }

    // The same refusal when the property points elsewhere: the record was judged on the build-time
    // directory, not on this one.
    [Fact]
    public void OnUnix_GateMode_AProjectDirectoryThatPointsElsewhere_KeepsTheRawSpelling_OnTheRecordedTrue()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string projectDirectory = _tree.At("other");
        const string spelled = "pkg/sub/../X.dll";

        CompiledProject project = Single(_tree.At("App/App.csproj"), projectDirectory, [Parameter("Analyzers", spelled)],
            liveLogger: true, agreement: Agrees(spelled));

        Assert.Equal([projectDirectory + "/pkg/sub/../X.dll"], project.Analyzers);
    }

    // An absolute spec is judged by the logger on its own spelling, so the differing join directory
    // refuses nothing: the record still applies.
    [Fact]
    public void OnUnix_GateMode_AnAbsoluteSpec_StillCollapsesOnTheRecordedTrue_WhenTheProjectDirectoryDiffers()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string spelled = _tree.At("pkg/sub/../X.dll");

        CompiledProject project = Single(_tree.At("App/App.csproj"), _tree.At("other"), [Parameter("Analyzers", spelled)],
            liveLogger: true, agreement: Agrees(spelled));

        Assert.Equal([_tree.At("pkg/X.dll")], project.Analyzers);
    }

    // msbuild mode has no record: the disk probe decides, whatever the join directory is - the clean
    // prefix collapses, the linked one keeps its raw spelling.
    [Fact]
    public void OnUnix_MsbuildMode_ADifferingProjectDirectory_StillLetsTheDiskProbeDecide()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string projectDirectory = _tree.At("other");
        _ = _tree.Dir("other/pkg/sub");
        _ = _tree.Dir("other/real/sub");
        _ = _tree.Link("other/link", _tree.At("other/real/sub"));
        const string clean = "pkg/sub/../X.dll";
        const string linked = "link/../Y.dll";

        CompiledProject project = Single(_tree.At("App/App.csproj"), projectDirectory,
            [Parameter("Analyzers", clean, linked)], liveLogger: false);

        Assert.Equal([projectDirectory + "/pkg/X.dll", projectDirectory + "/link/../Y.dll"], project.Analyzers);
    }

    // The NetCoreRoot mirror of the same guard: a relative MSBuildBinPath with an empty project
    // directory keeps its raw spelling (and an empty SDK version) even when the record says true.
    [Fact]
    public void OnUnix_GateMode_ARelativeMsBuildBinPathWithAnEmptyProjectDirectory_KeepsTheRawSpelling()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        const string binPath = "../dotnet/sdk/10.0.106";

        CompiledProject project = Single(_tree.At("App/App.csproj"), string.Empty, [],
            liveLogger: true, more: [("MSBuildBinPath", binPath)], binPathAgrees: true);

        Assert.Equal(binPath, project.Properties["NetCoreRoot"]);
        Assert.Equal(string.Empty, project.Properties["Sy11aSdkDirVersion"]);
    }

    // The same for a relative MSBuildBinPath and a project directory the logger did not judge by.
    [Fact]
    public void OnUnix_GateMode_ARelativeMsBuildBinPathWithADifferingProjectDirectory_KeepsTheRawSpelling()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string projectDirectory = _tree.At("other");
        const string binPath = "../dotnet/sdk/10.0.106";

        CompiledProject project = Single(_tree.At("App/App.csproj"), projectDirectory, [],
            liveLogger: true, more: [("MSBuildBinPath", binPath)], binPathAgrees: true);

        Assert.Equal(projectDirectory + "/" + binPath, project.Properties["NetCoreRoot"]);
        Assert.Equal(string.Empty, project.Properties["Sy11aSdkDirVersion"]);
    }

    // An absolute MSBuildBinPath with equal directories keeps today's behavior: the recorded true
    // collapses it into the NetCoreRoot.
    [Fact]
    public void OnUnix_GateMode_AnAbsoluteMsBuildBinPathWithEqualDirectories_StillCollapses()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string appDirectory = _tree.At("App");
        string binPath = _tree.At("dotnet/sdk/10.0.106");

        CompiledProject project = Single(appDirectory + "/App.csproj", appDirectory, [],
            liveLogger: true, more: [("MSBuildBinPath", binPath)], binPathAgrees: true);

        Assert.Equal(_tree.At("dotnet/"), project.Properties["NetCoreRoot"]);
        Assert.Equal("10.0.106", project.Properties["Sy11aSdkDirVersion"]);
    }
}
