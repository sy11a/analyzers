using Sy11a.Gate;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// T2b (#1246 follow-up, schema v6): <see cref="BypassFileCache.ImportAnchors"/> moves a finding whose imported file cannot
/// hold it (outside the repository, missing at lint time, build output) to the recorded <c>&lt;Import&gt;</c> element
/// that pulled the file in, walking the chain of importing files to the first one in the repository that exists and is
/// not build output; with no such importer there is no anchor, and <see cref="BypassScanner.AddProjectFileFallback"/>
/// keeps the project file, line 1. The record does not name the import that pulled in the defining file, so every
/// candidate anchors (fail closed, Opus review M2 of 92985711): an unchanged candidate cannot hide one on a changed line.
/// The tracked set is git's output parsed in memory; no git runs.
/// </summary>
public sealed class BypassFileCacheImportAnchorTests : IDisposable
{
    private const string RuleId = "SY-BUILDPROP";
    private const string Message = "X is set";

    private readonly TempDirectory _temp = new();
    private readonly string _repo;
    private readonly string _projectFile;
    private readonly string _directoryBuildProps;

    public BypassFileCacheImportAnchorTests()
    {
        _repo = _temp.Combine("repo");
        _projectFile = Existing("App/App.csproj");
        _directoryBuildProps = Existing("Directory.Build.props");
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AnImportOutsideTheRepository_AnchorsAtTheImportElementInTheProjectFile() =>
        Assert.Equal([(_projectFile, 7, 5)], AnchorsOf(Import(Outside("shared.props"), _projectFile, 7, 5)));

    [Fact]
    public void AnInRepositoryImportMissingAtLintTime_AnchorsAtItsImportElement()
    {
        string tier = Existing("eng/tier.props");
        string gone = Absolute("eng/gone.props");

        Assert.False(File.Exists(gone));
        Assert.Equal([(tier, 3, 5)], AnchorsOf(Import(tier, _projectFile, 4, 3), Import(gone, tier, 3, 5)));
    }

    [Fact]
    public void AnImportThatIsBuildOutput_AnchorsAtItsImportElement()
    {
        string generated = Existing("App/obj/App.csproj.nuget.g.props");
        CompiledProject project = Importing(Import(generated, _projectFile, 9, 3)) with { IntermediateDirectories = [Absolute("App/obj")] };

        Assert.Equal([(_projectFile, 9, 3)], Cache().ImportAnchors(project));
    }

    // A tracked file under obj/ is source, not build output: it can hold the finding, so it gives no anchor.
    [Fact]
    public void ATrackedImportUnderTheIntermediateDirectory_CanHoldTheFinding_AndGivesNoAnchor()
    {
        string tracked = Existing("App/obj/Tracked.props");
        CompiledProject project = Importing(Import(tracked, _projectFile, 9, 3)) with { IntermediateDirectories = [Absolute("App/obj")] };

        Assert.Empty(Cache(["App/obj/Tracked.props"]).ImportAnchors(project));
    }

    // Out of the repository, then build output, then the first in-repository file that exists: the walk passes both and
    // anchors at the element in eng/tier.props.
    [Fact]
    public void ChainedImports_WalkToTheFirstInRepositoryImporter()
    {
        string tier = Existing("eng/tier.props");
        string generated = Existing("App/obj/gen.props");
        string outer = Outside("outer.props");
        string inner = Outside("inner.props");

        CompiledProject project = Importing(
            Import(tier, _projectFile, 2, 3),
            Import(generated, tier, 4, 6),
            Import(outer, generated, 5, 1),
            Import(inner, outer, 8, 2)) with
        {
            IntermediateDirectories = [Absolute("App/obj")],
        };

        Assert.Equal([(tier, 4, 6)], Cache().ImportAnchors(project));
    }

    // M2 (fail closed): every import whose walk succeeds is a candidate, in event order; 92985711 kept the first only.
    [Fact]
    public void TwoAnchorableImports_BothAnchor_InEventOrder()
    {
        string tier = Existing("eng/tier.props");

        Assert.Equal([(tier, 6, 2), (_projectFile, 3, 4)], AnchorsOf(Import(Outside("a.props"), tier, 6, 2), Import(Outside("b.props"), _projectFile, 3, 4)));
    }

    // Two imports whose walks end at the same <Import> element give that anchor once.
    [Fact]
    public void TwoImportsWalkingToOneElement_GiveItsAnchorOnce()
    {
        string outer = Outside("outer.props");

        Assert.Equal([(_projectFile, 3, 4)], AnchorsOf(Import(outer, _projectFile, 3, 4), Import(Outside("inner.props"), outer, 8, 2)));
    }

    // M2: the SDK's implicit import anchors at the project file's Project line, first in event order, and every SDK file
    // under it walks back there; an out-of-repository <Import> added to Directory.Build.props is a candidate too, so the
    // changed Directory.Build.props line carries the finding. 92985711 gave the project file's line only.
    [Fact]
    public void TheSdkImplicitImportAndAnOutOfRepositoryImportInDirectoryBuildProps_BothAnchor() =>
        Assert.Equal([(_projectFile, 1, 2), (_directoryBuildProps, 4, 3)], Cache().ImportAnchors(SdkProjectImportingShared()));

    // An import that cannot be anchored (its importer is unknown) is passed over for one that can.
    [Fact]
    public void ADeadEndImport_IsPassedOverForALaterOneThatAnchors() =>
        Assert.Equal([(_projectFile, 3, 4)], AnchorsOf(Import(SdkImport), Import(Outside("b.props"), _projectFile, 3, 4)));

    [Fact]
    public void NoInRepositoryImporter_GivesNoAnchor()
    {
        string outer = Outside("outer.props");

        Assert.Empty(AnchorsOf(Import(outer, Outside("Sdk.props"), 1, 1), Import(Outside("inner.props"), outer, 8, 2)));
    }

    [Fact]
    public void AnImportWithNoRecordedElementLocation_GivesNoAnchor()
    {
        Assert.Empty(AnchorsOf(Import(Outside("a.props"), _projectFile, 0, 0)));
        Assert.Empty(AnchorsOf(Import(Outside("a.props"))));
    }

    // A recorded column MSBuild could not name (0) anchors at column 1, the first column of the line.
    [Fact]
    public void AZeroColumn_AnchorsAtColumnOne() =>
        Assert.Equal([(_projectFile, 7, 1)], AnchorsOf(Import(Outside("a.props"), _projectFile, 7, 0)));

    // Two out-of-repository files that name each other as importer end the walk, not loop it.
    [Fact]
    public void ACycleOfImporters_EndsTheWalkWithNoAnchor()
    {
        string a = Outside("a.props");
        string b = Outside("b.props");

        Assert.Empty(AnchorsOf(Import(a, b, 1, 1), Import(b, a, 1, 1)));
    }

    [Fact]
    public void EveryImportCanHoldTheFinding_GivesNoAnchor()
    {
        string tier = Existing("eng/tier.props");

        Assert.Empty(AnchorsOf(Import(tier, _projectFile, 2, 3)));
    }

    [Fact]
    public void TheFallback_IsAtTheImportAnchor_WhenTheProjectHasOne()
    {
        CompiledProject project = Importing(Import(Outside("shared.props"), _projectFile, 7, 5));

        ReportBuilder.FindingKey finding = Fallback(project);

        Assert.Equal(("App/App.csproj", 7, 5), (finding.Path, finding.StartLine, finding.StartColumn));
        Assert.Equal(Message + BypassScanner.SetOutsideRepoSuffix, finding.Message);
    }

    // M2: the fallback is emitted at every candidate, so the finding sits on the changed Directory.Build.props line as well
    // as on the project file's Project line; 92985711 emitted it at the project file only.
    [Fact]
    public void TheFallback_IsAtEveryImportAnchor_TheSdkImportAndTheDirectoryBuildPropsImport()
    {
        ReportBuilder.FindingKey[] findings = Fallbacks(SdkProjectImportingShared());

        Assert.Equal(
            [("App/App.csproj", 1, 2), ("Directory.Build.props", 4, 3)],
            findings.Select(static f => (f.Path, f.StartLine, f.StartColumn)));
        Assert.All(findings, static f => Assert.Equal(Message + BypassScanner.SetOutsideRepoSuffix, f.Message));
    }

    [Fact]
    public void TheFallback_IsAtTheProjectFileLineOne_WhenNoImportAnchors()
    {
        CompiledProject project = Importing(Import(SdkImport), Import(Outside("inner.props"), Outside("outer.props"), 8, 2));

        ReportBuilder.FindingKey finding = Fallback(project);

        Assert.Equal(("App/App.csproj", 1, 1), (finding.Path, finding.StartLine, finding.StartColumn));
        Assert.Equal(Message + BypassScanner.SetOutsideRepoSuffix, finding.Message);
    }

    [Fact]
    public void ANullProject_Throws() => Assert.Throws<ArgumentNullException>(() => Cache().ImportAnchors(null!));

    private string Absolute(string relative) => Path.Combine(_repo, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Outside(string name) => _temp.Combine("outside", name);

    private string Existing(string relative)
    {
        string path = Absolute(relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "<Project />");
        return path;
    }

    private CompiledProject Importing(params BuildEvidenceImport[] imports) =>
        new("App", "net10.0", string.Empty, _projectFile) { Imports = imports };

    private IReadOnlyList<(string File, int Line, int Column)> AnchorsOf(params BuildEvidenceImport[] imports) =>
        Cache().ImportAnchors(Importing(imports));

    private BypassFileCache Cache(string[]? tracked = null) =>
        new(_repo, TrackedFiles.FromGitOutput(string.Join('\0', tracked ?? ["App/App.csproj", "eng/tier.props"]), _repo), selfPolicy: false);

    // An SDK-style project as a real build records it: Sdk.props imported implicitly from the Project element (line 1,
    // column 2), Microsoft.Common.props under it, Directory.Build.props (in the repository) under that, and an
    // out-of-repository shared.props imported on line 4 of Directory.Build.props.
    private CompiledProject SdkProjectImportingShared()
    {
        string sdkProps = Outside("Sdk.props");
        string commonProps = Outside("Microsoft.Common.props");

        return Importing(
            Import(sdkProps, _projectFile, 1, 2),
            Import(commonProps, sdkProps, 10, 3),
            Import(_directoryBuildProps, commonProps, 20, 3),
            Import(Outside("shared.props"), _directoryBuildProps, 4, 3),
            Import(Outside("Sdk.targets"), _projectFile, 1, 2));
    }

    private ReportBuilder.FindingKey[] Fallbacks(CompiledProject project)
    {
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups = [];
        BypassScanner.AddProjectFileFallback(_repo, project, RuleId, Message, Cache(), groups);
        return [.. groups.Keys.OrderBy(static k => k.Path, StringComparer.Ordinal)];
    }

    private ReportBuilder.FindingKey Fallback(CompiledProject project)
    {
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups = [];
        BypassScanner.AddProjectFileFallback(_repo, project, RuleId, Message, Cache(), groups);
        return Assert.Single(groups).Key;
    }
}
