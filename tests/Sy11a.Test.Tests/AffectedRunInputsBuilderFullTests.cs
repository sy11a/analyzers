using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// `AffectedRunInputsBuilder.BuildForFull` (#345): every production `.cs` source is a WholeFile change.
public sealed class AffectedRunInputsBuilderFullTests : IDisposable
{
    private readonly FullScenario _world = new();

    public void Dispose() => _world.Dispose();

    private AffectedRunInputs Inputs()
    {
        _world.WriteFacts();
        return _world.Inputs();
    }

    [Fact]
    public void EveryProductionSource_IsAWholeFileChange_AndTheTestProjectIsNot()
    {
        _world.AddRiskySource("a.cs");
        _world.AddRiskySource("sub/b.cs");

        AffectedRunInputs inputs = Inputs();

        Assert.Equal(["src/A/a.cs", "src/A/sub/b.cs"], inputs.Changes.ChangedLines.Files.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(inputs.Changes.ChangedLines.Files.Values, static f => Assert.True(f.WholeFile));
        Assert.Equal(["src/A/A.csproj"], inputs.Changes.HeadProjectFiles, StringComparer.Ordinal);
        Assert.Equal([_world.ProjectA], inputs.ProductionProjects, StringComparer.Ordinal);
        Assert.Equal([_world.ProjectTests, _world.ProjectA], inputs.SmallTestedProjects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Empty(inputs.Changes.DeletedTests);
        Assert.Empty(inputs.Changes.TouchedTestKeys);
    }

    [Fact]
    public void BinObjAndOutsideRepositorySources_AreSkipped()
    {
        _world.AddRiskySource("a.cs");
        _world.AddRawSource("obj/Debug/net10.0/A.AssemblyInfo.cs");
        _world.AddRawSource("bin/Debug/Gen.cs");
        _world.AddRawSource("../../../outside/Elsewhere.cs");

        AffectedRunInputs inputs = Inputs();

        Assert.Equal(["src/A/a.cs"], inputs.Changes.ChangedLines.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void ARepositoryUnderABinFolder_StillKeepsItsSources()
    {
        using TempDirectory parent = new();
        string root = parent.Combine("bin", "repo");
        string project = Path.Combine(root, "src", "A", "A.csproj");
        _ = parent.WriteFile("graph/a.test.txt", $"project={project}\nisTestProject=\nisTestingPlatformApplication=\ntier=");
        BuildEvidenceProject compiled = EvidenceFactory.CompiledProject(project, "a.cs");
        CscEvidenceIndex evidence = CscEvidenceIndex.Build([EvidenceFactory.Record(compiled)]);
        ProjectGraph graph = new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [project] = [] });

        AffectedRunInputs inputs = AffectedRunInputsBuilder.BuildForFull(graph, evidence, parent.Path, root);

        Assert.Equal(["src/A/a.cs"], inputs.Changes.ChangedLines.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void ALinkedFileAndADuplicateFact_AppearOnce()
    {
        _world.AddRiskySource("a.cs");
        _world.AddRawSource("a.cs");
        _ = _world.Temp.WriteFile("graph/dup.test.txt", $"project={_world.ProjectA.Replace("/A/", "/B/../A/", StringComparison.Ordinal)}\nisTestProject=\nisTestingPlatformApplication=\ntier=");

        AffectedRunInputs inputs = Inputs();

        _ = Assert.Single(inputs.Changes.ChangedLines.Files);
        Assert.Equal(["src/A/A.csproj"], inputs.Changes.HeadProjectFiles, StringComparer.Ordinal);
        Assert.Equal([_world.ProjectA], inputs.ProductionProjects, StringComparer.Ordinal);
    }

    [Fact]
    public void AProductionProjectWithoutCscEvidence_ContributesNoSources()
    {
        _world.WriteFacts();

        AffectedRunInputs inputs = AffectedRunInputsBuilder.BuildForFull(
            _world.Graph(), CscEvidenceIndex.Empty, _world.Temp.Path, _world.Repo.Path);

        Assert.Empty(inputs.Changes.ChangedLines.Files);
        Assert.Equal([_world.ProjectA], inputs.ProductionProjects, StringComparer.Ordinal);
    }
}
