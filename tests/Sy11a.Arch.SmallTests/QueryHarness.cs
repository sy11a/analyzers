using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Several independent projects in an <c>AdhocWorkspace</c> whose documents also exist on disk under a temp directory (the repository root), for section 3 of
/// <c>pack</c>, <c>similar</c> and <c>refs</c> in process. A file name may climb out of its project (<c>../Shared/X.cs</c>): two projects then compile one file.
/// </summary>
internal sealed class QueryHarness : IDisposable
{
    // A manifest without layers or rules, for the queries that need none.
    public const string NoRules = "version: 1\nrules: []\n";

    private readonly AdhocWorkspace _workspace;

    private readonly ArchitectureManifest _manifest;

    private QueryHarness(TempDirectory directory, AdhocWorkspace workspace, LoadedSolution loaded, ArchitectureManifest manifest)
    {
        Directory = directory;
        _workspace = workspace;
        Loaded = loaded;
        _manifest = manifest;
    }

    public TempDirectory Directory { get; }

    public LoadedSolution Loaded { get; }

    public static async Task<QueryHarness> CreateAsync(string manifest, IReadOnlyList<ProjectSpec> projects, CancellationToken cancellationToken)
    {
        TempDirectory directory = new();
        AdhocWorkspace workspace = new();
        Solution solution = workspace.CurrentSolution;
        List<ProjectId> ids = [];
        foreach (ProjectSpec spec in projects)
        {
            ProjectId id = ProjectId.CreateNewId(spec.Name);
            ids.Add(id);
            solution = AddProject(solution, directory, id, spec);
        }

        List<LoadedProject> loadedProjects = [];
        foreach (ProjectId id in ids)
        {
            Project project = solution.GetProject(id)!;
            Compilation compilation = (await project.GetCompilationAsync(cancellationToken))!;
            loadedProjects.Add(new LoadedProject(project.Name, project.FilePath!, project.AssemblyName, IsTestProject: false, id, compilation));
        }

        return new QueryHarness(directory, workspace, new LoadedSolution(solution, loadedProjects), RulePassHarness.ParseManifest(manifest));
    }

    /// <summary>
    /// What <c>pack</c> prints for the given file arguments (repo-relative paths) under <paramref name="budgetTokens"/>.
    /// </summary>
    public async Task<string> PackAsync(int budgetTokens, CancellationToken cancellationToken, params string[] arguments)
    {
        BuildOutcome outcome = await TouchedSetBuilder.BuildAsync(Loaded.Solution, Directory.Path, Directory.Path, arguments, cancellationToken);
        TouchedSet touched = Assert.IsType<BuildOutcome.Ok>(outcome).Set;
        string text = await PackOutput.BuildForPackAsync(touched, _manifest, new RuleEngine(_manifest), Loaded, Directory.Path, budgetTokens, profileMode: false, cancellationToken);
        return text.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// What <c>similar</c> prints for the given root type ids.
    /// </summary>
    public string Similar(CancellationToken cancellationToken, params string[] rootTypeIds)
        => PackOutput.BuildForSimilar(rootTypeIds, Loaded, Directory.Path, profileMode: false, cancellationToken).ReplaceLineEndings("\n");

    public SymbolOutcome Resolve(string argument, CancellationToken cancellationToken)
        => SymbolResolver.Resolve(argument, Loaded, cancellationToken);

    /// <summary>
    /// What <c>refs</c> prints for an argument that resolves to one symbol.
    /// </summary>
    public async Task<string> RefsAsync(string argument, CancellationToken cancellationToken)
    {
        SymbolOutcome outcome = Resolve(argument, cancellationToken);
        ISymbol symbol = Assert.IsType<SymbolOutcome.Resolved>(outcome).Symbol;
        string text = await PackOutput.BuildForRefsAsync(symbol, Loaded, Directory.Path, profileMode: false, cancellationToken);
        return text.ReplaceLineEndings("\n");
    }

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Dispose();
    }

    private static Solution AddProject(Solution solution, TempDirectory directory, ProjectId id, ProjectSpec spec)
    {
        Solution result = solution.AddProject(NewProject(directory, id, spec.Name));
        foreach (SourceFile file in spec.Files)
        {
            result = AddDocument(result, directory, id, spec.Name, file);
        }

        return result;
    }

    private static ProjectInfo NewProject(TempDirectory directory, ProjectId id, string name)
    {
        return ProjectInfo.Create(
            id,
            VersionStamp.Create(),
            name,
            name,
            LanguageNames.CSharp,
            filePath: directory.Combine(name, name + ".csproj"),
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: [InMemorySolution.CoreReference]);
    }

    private static Solution AddDocument(Solution solution, TempDirectory directory, ProjectId id, string project, SourceFile file)
    {
        string full = Path.GetFullPath(directory.Combine(project, file.Name));
        string path = directory.WriteFile(Path.GetRelativePath(directory.Path, full), file.Text);
        return solution.AddDocument(DocumentId.CreateNewId(id), Path.GetFileName(path), SourceText.From(file.Text), filePath: path);
    }
}
