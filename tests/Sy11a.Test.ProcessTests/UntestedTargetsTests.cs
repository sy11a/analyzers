using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #456 (0001 R-061): the real `sy11a-test.targets`, run by the real `dotnet restore` and `dotnet msbuild` of the `--full`
// graph read, writes one `.untested.txt` per project: the own-compile count (Compile items from the project's own tree,
// not under obj/, not AutoGen) and the references that count for R-061 (all but OutputItemType=Analyzer; a
// ReferenceOutputAssembly="false" one counts). The projects have no package references, so the restore needs no
// package source.
[Collection(ConsoleCollection.Name)]
public sealed class UntestedTargetsTests : IDisposable
{
    // One own file (Code.cs, from the default glob) plus three Compile items that must not count: a file under obj/,
    // a file linked from outside the project directory, and an AutoGen file.
    private const string CodeItems = """
        <Compile Remove="Generated/**" />
        <Compile Include="obj/Stale.cs" />
        <Compile Include="../Shared/Linked.cs" />
        <Compile Include="Generated/Gen.cs" AutoGen="true" />
        """;

    // A plain reference, a ReferenceOutputAssembly="false" one (counts) and an analyzer one (lower case: the compare
    // ignores case; does not count).
    private const string TestReferences = """
        <ProjectReference Include="../Code/Code.csproj" />
        <ProjectReference Include="../Content/Content.csproj" ReferenceOutputAssembly="false" />
        <ProjectReference Include="../Analyzer/Analyzer.csproj" ReferenceOutputAssembly="false" OutputItemType="analyzer" />
        """;

    private const string Source = "namespace Fixture;\n\npublic static class Probe\n{\n}\n";

    private readonly GraphReadRepository _repo = new();

    public void Dispose() => _repo.Dispose();

    private string Project(string name) => _repo.Project(name);

    [Fact]
    public async Task GraphRead_WritesTheOwnCompileCountAndTheReferencesThatCountForR061Async()
    {
        await ReadFixtureGraphAsync();
        IReadOnlyDictionary<string, UntestedInputs> inputs = UntestedInputsReader.Read(_repo.GraphDirectory);

        Assert.Equal(1, inputs[Project("Code")].OwnCompileCount);
        Assert.Empty(inputs[Project("Code")].CountedReferences);
        Assert.Equal(0, inputs[Project("Content")].OwnCompileCount);
        Assert.Equal(1, inputs[Project("Analyzer")].OwnCompileCount);
        Assert.Equal(2, inputs[Project("Code.Tests")].OwnCompileCount);
        Assert.Equal(
            [Project("Code"), Project("Content")],
            inputs[Project("Code.Tests")].CountedReferences.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);

        // The R-061 rule over these facts: Code and Content are tested, Analyzer (an analyzer reference only) is not.
        Assert.Equal(
            [Project("Analyzer")],
            UntestedProjects.Find(TestFactsReader.Read(_repo.GraphDirectory), inputs, limitTo: null));
    }

    // The files themselves: one per project, line 1 the project, line 2 the count, then the counted references.
    [Fact]
    public async Task GraphRead_WritesOneUntestedFilePerProjectInTheDocumentedLineFormatAsync()
    {
        await ReadFixtureGraphAsync();
        Dictionary<string, string[]> byProject = [with(StringComparer.Ordinal)];
        foreach (string file in Directory.GetFiles(_repo.GraphDirectory, "*.untested.txt"))
        {
            string[] lines = await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken);
            byProject.Add(lines[0], lines);
        }

        Assert.Equal(
            [Project("Analyzer"), Project("Code.Tests"), Project("Code"), Project("Content")],
            byProject.Keys.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Equal([Project("Code"), "ownCompile=1"], byProject[Project("Code")], StringComparer.Ordinal);
        Assert.Equal([Project("Content"), "ownCompile=0"], byProject[Project("Content")], StringComparer.Ordinal);
        Assert.Equal(
            [Project("Code.Tests"), "ownCompile=2", Project("Code"), Project("Content")],
            byProject[Project("Code.Tests")],
            StringComparer.Ordinal);
    }

    private async Task ReadFixtureGraphAsync()
    {
        _repo.WriteProject("Code", GraphReadRepository.ProjectXml(items: CodeItems));
        _repo.WriteProject("Content", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Analyzer", GraphReadRepository.ProjectXml());
        _repo.WriteProject("Code.Tests", GraphReadRepository.ProjectXml(GraphReadRepository.SmallTestProperties, TestReferences));
        foreach (string file in new[]
        {
            "Code/Code.cs", "Code/obj/Stale.cs", "Code/Generated/Gen.cs", "Shared/Linked.cs",
            "Analyzer/Rule.cs", "Code.Tests/CodeTests.cs", "Code.Tests/AlsoTests.cs",
        })
        {
            _ = _repo.WriteFile("src/" + file, Source);
        }

        _ = _repo.WriteFile("src/Content/readme.txt", "content only");
        _ = await _repo.ReadTargetAsync(_repo.WriteSolution("Code", "Content", "Analyzer", "Code.Tests"));
    }
}
