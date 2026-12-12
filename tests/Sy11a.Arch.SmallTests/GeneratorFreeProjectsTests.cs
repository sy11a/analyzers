using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The projects the load child leaves uncompiled (#1369 S2b, <see cref="GeneratorFreeProjects"/>): a project with no
/// generator, no key in its options and no <c>AssemblyKey</c> or <c>\u</c> escape in its code is skipped, and the result the
/// child writes for it uncompiled is the one its compile would write; a project whose code spells <c>AssemblyKey</c> is still
/// compiled.
/// </summary>
public sealed class GeneratorFreeProjectsTests : IDisposable
{
    private readonly AdhocWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A C# library at /generator-free/<name> with the one document `source`, the core library and no analyzer reference.
    private Project AddProject(string name, string source)
    {
        ProjectId id = ProjectId.CreateNewId(name);
        string directory = "/generator-free/" + name;
        ProjectInfo info = ProjectInfo.Create(
            id,
            VersionStamp.Default,
            name,
            name,
            LanguageNames.CSharp,
            filePath: Path.Combine(directory, name + ".csproj"),
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            documents: [Document(id, Path.Combine(directory, name + ".cs"), source)],
            metadataReferences: [InMemorySolution.CoreReference]);
        return _workspace.AddProject(info);
    }

    private static DocumentInfo Document(ProjectId id, string path, string source)
    {
        return DocumentInfo.Create(
            DocumentId.CreateNewId(id),
            Path.GetFileName(path),
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(source), VersionStamp.Default)),
            filePath: path);
    }

    private static string Written(LoadResultProject project)
    {
        LoadResult result = new(LoadResult.CurrentSchema, "00", LoadResultStatus.Ok, Failure: null, [], [], [project], []);
        return JsonSerializer.Serialize(result, LoadResultJsonContext.Default.LoadResult);
    }

    private static LoadResultEvaluationRecorder Recorder(LoadResultPathInterner paths) => new(new NoEvaluation(), paths);

    // The skipped project's uncompiled result equals its compiled one, byte for byte, and its paths are the same table.
    [Fact]
    public async Task ASkippedProjectsResult_EqualsTheCompiledOneAsync()
    {
        Project plain = AddProject("Plain", "namespace Plain\n{\n    public sealed class Thing\n    {\n    }\n}\n");
        Solution solution = _workspace.CurrentSolution;
        Dictionary<ProjectId, int> ids = new() { [plain.Id] = 0 };

        HashSet<ProjectId> skipped = await GeneratorFreeProjects.FindAsync(solution, Token);

        Assert.Contains(plain.Id, skipped);
        LoadResultPathInterner uncompiledPaths = new();
        LoadResultPathInterner compiledPaths = new();
        string uncompiled = Written(LoadResultProjectWriter.WriteUncompiled(solution.GetProject(plain.Id)!, ids, uncompiledPaths, Recorder(uncompiledPaths)));
        string compiled = Written(await LoadResultProjectWriter.WriteAsync(solution.GetProject(plain.Id)!, ids, compiledPaths, Recorder(compiledPaths), Token));
        Assert.Equal(compiled, uncompiled);
        Assert.Equal(compiledPaths.Paths, uncompiledPaths.Paths, StringComparer.Ordinal);
    }

    // `AssemblyKey` anywhere in a document's text (an [assembly: AssemblyKeyName] could give the identity a key) keeps the
    // project compiled, as does a \u escape that could spell it; the project beside it is still skipped.
    [Theory]
    [InlineData("[assembly: System.Reflection.AssemblyKeyName(\"key\")]\nnamespace Keyed { }\n")]
    [InlineData("// AssemblyKey\nnamespace Keyed { }\n")]
    [InlineData("namespace Keyed { internal static class Names { public const string Name = \"\\u0041\"; } }\n")]
    public async Task AProjectWhoseCodeSaysAssemblyKey_IsStillCompiledAsync(string source)
    {
        Project keyed = AddProject("Keyed", source);
        Project plain = AddProject("Plain", "namespace Plain { }\n");

        HashSet<ProjectId> skipped = await GeneratorFreeProjects.FindAsync(_workspace.CurrentSolution, Token);

        Assert.DoesNotContain(keyed.Id, skipped);
        Assert.Contains(plain.Id, skipped);
    }

    private sealed class NoEvaluation : IProjectEvaluation
    {
        public IReadOnlyList<EvaluatedProjectReference> Read(string projectPath) => [];

        public string GetProperty(string projectPath, string name) => string.Empty;

        public IReadOnlyList<string> ReadItems(string projectPath, string itemName) => [];
    }
}
