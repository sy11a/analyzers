using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #1233: the real `sy11a-test.targets`, run by the real `dotnet restore` and `dotnet msbuild` of the `--full` graph read, writes a `.reads.txt` per
// project: line 1 the project, then the absolute path of every `Sy11aTestRepositoryReads` item (a glob expanded to the files it matches) and the
// patterns of the `Sy11aTestRepositoryReadPatterns` property as they are, glob unexpanded. A project that declares nothing still writes its file. Both rows
// fail on the base commit, where the targets write no `.reads.txt`: the reader finds no entry for any project.
[Collection(ConsoleCollection.Name)]
public sealed class ReadsTargetsTests : IDisposable
{
    private readonly GraphReadRepository _repo = new();

    public void Dispose() => _repo.Dispose();

    private string RepositoryRoot => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_repo.Project("Reads.Tests"))!, "..", ".."));

    [Fact]
    public async Task GraphRead_WritesTheDeclaredReadsAndThePatternsOfEachProjectAsync()
    {
        _ = _repo.WriteFile("catalog/one.json", "{}");
        _ = _repo.WriteFile("catalog/two.json", "{}");
        _repo.WriteProject("Plain.Tests", GraphReadRepository.ProjectXml(GraphReadRepository.SmallTestProperties));
        _repo.WriteProject(
            "Reads.Tests",
            GraphReadRepository.ProjectXml(
                GraphReadRepository.SmallTestProperties
                    + "<Sy11aTestRepositoryReadPatterns>$(MSBuildThisFileDirectory)../../src/*/Cli/CliRoot.cs</Sy11aTestRepositoryReadPatterns>",
                """
                <Sy11aTestRepositoryReads Include="../../global.json" />
                <Sy11aTestRepositoryReads Include="../../catalog/*" />
                """));

        _ = await _repo.ReadTargetAsync(_repo.WriteSolution("Plain.Tests", "Reads.Tests"));

        IReadOnlyDictionary<string, IReadOnlySet<string>> reads = ReadsReader.Read(_repo.GraphDirectory);
        string root = RepositoryRoot;
        Assert.Equal(
            [
                Path.Combine(root, "catalog", "one.json"),
                Path.Combine(root, "catalog", "two.json"),
                Path.Combine(root, "global.json"),
                Path.Combine(root, "src", "*", "Cli", "CliRoot.cs"),
            ],
            reads[_repo.Project("Reads.Tests")].Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
        Assert.Empty(reads[_repo.Project("Plain.Tests")]);
    }
}
