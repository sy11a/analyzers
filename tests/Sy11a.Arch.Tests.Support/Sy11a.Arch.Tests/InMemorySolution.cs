using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// A <see cref="LoadedSolution"/> built from an <c>AdhocWorkspace</c>: what <c>init</c> works on, without MSBuild.
/// </summary>
internal sealed class InMemorySolution : IDisposable
{
    private static readonly string[] _platformAssemblies =
    [
        "System.Private.CoreLib",
        "System.Runtime",
        "System.Collections",
        "System.Linq",
        "System.Console",
        "System.Threading",
        "System.Threading.Tasks",
        "System.Memory",
    ];

    /// <summary>
    /// The core library reference, read from disk once per test process and shared by every test here: Roslyn reads the file into native memory
    /// that only a finalizer frees (#343).
    /// </summary>
    internal static readonly MetadataReference CoreReference = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);

    private static readonly Lazy<IReadOnlyList<MetadataReference>> _platformReferences = new(() =>
    {
        string directory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return [.. _platformAssemblies.Select(name => MetadataReference.CreateFromFile(Path.Combine(directory, name + ".dll")))];
    });

    private readonly AdhocWorkspace _workspace;

    private InMemorySolution(AdhocWorkspace workspace, LoadedSolution loaded)
    {
        _workspace = workspace;
        Loaded = loaded;
    }

    internal LoadedSolution Loaded { get; }

    public static async Task<InMemorySolution> CreateAsync(IReadOnlyList<ProjectSpec> specs, CancellationToken cancellationToken)
    {
        AdhocWorkspace workspace = new();
        Dictionary<string, ProjectId> ids = [with(StringComparer.Ordinal)];
        Solution solution = workspace.CurrentSolution;
        foreach (ProjectSpec spec in specs)
        {
            solution = AddProject(solution, spec, ids);
        }

        Assert.True(workspace.TryApplyChanges(solution));
        LoadedSolution loaded = await LoadAsync(workspace.CurrentSolution, specs, ids, cancellationToken);
        return new InMemorySolution(workspace, loaded);
    }

    /// <summary>
    /// The one project <c>App</c> with the one file <c>App.cs</c> that holds <paramref name="source"/>.
    /// </summary>
    public static ProjectSpec[] SingleApp(string source) => [new ProjectSpec("App", IsTest: false, [new SourceFile("App.cs", source)])];

    /// <summary>
    /// A library with the given source, to reference from a project.
    /// </summary>
    public static MetadataReference Library(string assemblyName, string source, CancellationToken cancellationToken)
    {
        CSharpCompilation compilation = CreateLibraryCompilation(assemblyName, source, cancellationToken);
        return EmitReference(compilation, cancellationToken);
    }

    public void Dispose() => _workspace.Dispose();

    private static CSharpCompilation CreateLibraryCompilation(string assemblyName, string source, CancellationToken cancellationToken)
    {
        return CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, cancellationToken: cancellationToken)],
            _platformReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static MetadataReference EmitReference(CSharpCompilation compilation, CancellationToken cancellationToken)
    {
        using MemoryStream image = new();
        EmitResult result = compilation.Emit(image, cancellationToken: cancellationToken);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error)));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static Solution AddProject(Solution solution, ProjectSpec spec, Dictionary<string, ProjectId> ids)
    {
        ProjectId id = ProjectId.CreateNewId(spec.Name);
        ids.Add(spec.Name, id);
        Solution result = solution.AddProject(CreateProjectInfo(id, spec, ids));
        foreach (SourceFile file in spec.Files)
        {
            result = result.AddDocument(DocumentId.CreateNewId(id), file.Name, SourceText.From(file.Text), filePath: $"/work/{spec.Name}/{file.Name}");
        }

        return spec.EditorConfig is null
            ? result
            : result.AddAnalyzerConfigDocument(DocumentId.CreateNewId(id), ".editorconfig", SourceText.From(spec.EditorConfig), filePath: $"/work/{spec.Name}/.editorconfig");
    }

    private static ProjectInfo CreateProjectInfo(ProjectId id, ProjectSpec spec, Dictionary<string, ProjectId> ids)
    {
        return ProjectInfo.Create(
            id,
            VersionStamp.Create(),
            spec.Name,
            spec.Name,
            LanguageNames.CSharp,
            filePath: $"/work/{spec.Name}/{spec.Name}.csproj",
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            projectReferences: (spec.ProjectReferences ?? []).Select(name => new ProjectReference(ids[name])),
            metadataReferences: [.. _platformReferences.Value, .. spec.References ?? []]);
    }

    private static async Task<LoadedSolution> LoadAsync(Solution solution, IReadOnlyList<ProjectSpec> specs, Dictionary<string, ProjectId> ids, CancellationToken cancellationToken)
    {
        List<LoadedProject> projects = [];
        foreach (ProjectSpec spec in specs)
        {
            Project project = solution.GetProject(ids[spec.Name])!;
            Compilation compilation = (await project.GetCompilationAsync(cancellationToken))!;
            projects.Add(new LoadedProject(spec.Name, project.FilePath!, spec.Name, spec.IsTest, project.Id, compilation));
        }

        return new LoadedSolution(solution, projects);
    }
}
