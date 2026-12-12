using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #246: the real `sy11a-test.targets`, run by the real `dotnet restore` and `dotnet msbuild` of the `--full` graph read,
// writes an `.asmref.txt` that keeps the assembly references and leaves the `ReferenceOutputAssembly="false"` ones
// out, while the `.ref.txt` graph keeps every reference. The projects have no package references, so the restore
// needs no package source.
[Collection(ConsoleCollection.Name)]
public sealed class AsmRefTargetsTests : IDisposable
{
    // `Both` is referenced twice, once as a build-order reference and once as an assembly: the shape of a project
    // that `Directory.Build.props` injects as an analyzer and a test project references again.
    private const string TestReferences = """
        <ProjectReference Include="../Lib/Lib.csproj" />
        <ProjectReference Include="../Analyzer/Analyzer.csproj" ReferenceOutputAssembly="false" OutputItemType="Analyzer" />
        <ProjectReference Include="../Both/Both.csproj" ReferenceOutputAssembly="false" />
        <ProjectReference Include="../Both/Both.csproj" />
        """;

    private readonly GraphReadRepository _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task GraphRead_WritesAnAsmRefFileWithoutTheReferenceOutputAssemblyFalseReferenceAsync()
    {
        _repo.WriteProject("Lib", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Analyzer", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Both", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Lib.Tests", GraphReadRepository.ProjectXml(GraphReadRepository.SmallTestProperties, TestReferences));

        ProjectGraph graph = await _repo.ReadTargetAsync(_repo.WriteSolution("Lib", "Analyzer", "Both", "Lib.Tests"));

        Assert.Equal(
            [_repo.Project("Analyzer"), _repo.Project("Both"), _repo.Project("Lib")],
            graph.DirectReferences(_repo.Project("Lib.Tests")).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        IReadOnlyDictionary<string, IReadOnlySet<string>> asmRefs = AsmRefReader.Read(_repo.GraphDirectory);
        Assert.Equal(
            [_repo.Project("Both"), _repo.Project("Lib")],
            asmRefs[_repo.Project("Lib.Tests")].Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Empty(asmRefs[_repo.Project("Lib")]);
    }

    // #1196: the `.anaedge.txt` lists the ProjectReference items a `Directory.Build.props` declares as an analyzer or
    // build-order reference (`Analyzer`: OutputItemType; `BuildOrder`: ReferenceOutputAssembly="false" alone), and
    // leaves out a path the project file names again (`Both`, an assembly reference of the test project) and every
    // analyzer reference a project file declares itself (`Lib`'s own `Analyzer` reference stays a real edge).
    [Fact]
    public async Task GraphRead_WritesTheDirectoryBuildPropsAnalyzerEdgesWithoutTheProjectFileOnesAsync()
    {
        _ = _repo.WriteFile("Directory.Build.props", """
            <Project>
              <ItemGroup Condition="'$(MSBuildProjectName)' == 'Lib.Tests'">
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Analyzer/Analyzer.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/BuildOrder/BuildOrder.csproj" ReferenceOutputAssembly="false" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Both/Both.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);
        _repo.WriteProject("Analyzer", GraphReadRepository.ProjectXml());
        _repo.WriteProject("BuildOrder", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Both", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Lib", GraphReadRepository.ProjectXml(
            items: """<ProjectReference Include="../Analyzer/Analyzer.csproj" ReferenceOutputAssembly="false" OutputItemType="Analyzer" />"""));
        _repo.WriteProject("Lib.Tests", GraphReadRepository.ProjectXml(
            GraphReadRepository.SmallTestProperties,
            """
            <ProjectReference Include="../Lib/Lib.csproj" />
            <ProjectReference Include="../Both/Both.csproj" />
            """));

        ProjectGraph graph = await _repo.ReadTargetAsync(_repo.WriteSolution("Analyzer", "BuildOrder", "Both", "Lib", "Lib.Tests"));

        Assert.Equal(
            [_repo.Project("Analyzer"), _repo.Project("Both"), _repo.Project("BuildOrder"), _repo.Project("Lib")],
            graph.DirectReferences(_repo.Project("Lib.Tests")).Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        IReadOnlyDictionary<string, IReadOnlySet<string>>? edges = AnalyzerEdgeReader.Read(_repo.GraphDirectory);
        Assert.NotNull(edges);
        Assert.Equal(
            [_repo.Project("Analyzer"), _repo.Project("BuildOrder")],
            edges[_repo.Project("Lib.Tests")].Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Empty(edges[_repo.Project("Lib")]);
        Assert.Empty(edges[_repo.Project("Analyzer")]);
    }
}
