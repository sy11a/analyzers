using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #396: the real `sy11a-test.targets`, run by the real `dotnet restore` and `dotnet msbuild` of the `--full` graph read.
// A project-file target walks its ProjectReference closure, so each project of the closure writes its own `.test.txt`
// and `.ref.txt`; a diamond writes the shared project once; a solution target leaves the walk to the solution build.
[Collection(ConsoleCollection.Name)]
public sealed class ProjectTargetClosureTargetsTests : IDisposable
{
    private const string CoreReference = """<ProjectReference Include="../Core/Core.csproj" />""";

    // Lib.Tests reaches Core twice, through Lib and through Lib2: a diamond.
    private const string TestReferences = """
        <ProjectReference Include="../Lib/Lib.csproj" />
        <ProjectReference Include="../Lib2/Lib2.csproj" />
        """;

    private readonly GraphReadRepository _repo = new();

    public void Dispose() => _repo.Dispose();

    private string[] AllProjects() => [_repo.Project("Core"), _repo.Project("Lib"), _repo.Project("Lib2"), _repo.Project("Lib.Tests")];

    // Writes the four projects and their solution; returns the solution's full path.
    private string WriteDiamond()
    {
        _repo.WriteProject("Core", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Lib", GraphReadRepository.ProjectXml(items: CoreReference));
        _repo.WriteProject("Lib2", GraphReadRepository.ProjectXml(items: CoreReference));
        _repo.WriteProject("Lib.Tests", GraphReadRepository.ProjectXml(GraphReadRepository.SmallTestProperties, TestReferences));
        return _repo.WriteSolution("Core", "Lib", "Lib2", "Lib.Tests");
    }

    private async Task<(ProjectGraph Graph, string GraphDirectory)> ReadGraphAsync(string target)
        => (await _repo.ReadTargetAsync(target), _repo.GraphDirectory);

    [Fact]
    public async Task ProjectFileTarget_WritesGraphAndFactsForTheWholeClosureOnceEachAsync()
    {
        _ = WriteDiamond();

        (ProjectGraph graph, string graphDirectory) = await ReadGraphAsync(_repo.Project("Lib.Tests"));

        Assert.Equal(AllProjects().Order(StringComparer.Ordinal), graph.Projects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal([_repo.Project("Core")], graph.DirectReferences(_repo.Project("Lib")), StringComparer.Ordinal);
        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(graphDirectory);
        Assert.Equal(4, facts.Count);
        Assert.Equal(AllProjects().Order(StringComparer.Ordinal), facts.Select(f => f.ProjectPath).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        _ = Assert.Single(facts, f => f.ProjectPath == _repo.Project("Core"));
        Assert.Equal(4, Directory.GetFiles(graphDirectory, "*.test.txt").Length);
        Assert.Equal(4, Directory.GetFiles(graphDirectory, "*.ref.txt").Length);
    }

    [Fact]
    public async Task SolutionTarget_WritesOneFactsFileAndOneGraphFilePerProjectAsync()
    {
        string solution = WriteDiamond();

        (ProjectGraph graph, string graphDirectory) = await ReadGraphAsync(solution);

        Assert.Equal(AllProjects().Order(StringComparer.Ordinal), graph.Projects.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(4, Directory.GetFiles(graphDirectory, "*.test.txt").Length);
        Assert.Equal(4, Directory.GetFiles(graphDirectory, "*.ref.txt").Length);
        Assert.Equal(4, TestFactsReader.Read(graphDirectory).Count);
    }

    [Fact]
    public async Task ProjectFileTarget_WithoutProjectReferencesIsTheOnlyProjectAsync()
    {
        _ = WriteDiamond();

        (ProjectGraph graph, string graphDirectory) = await ReadGraphAsync(_repo.Project("Core"));

        Assert.Equal([_repo.Project("Core")], graph.Projects);
        _ = Assert.Single(TestFactsReader.Read(graphDirectory));
        _ = Assert.Single(Directory.GetFiles(graphDirectory, "*.ref.txt"));
    }
}
