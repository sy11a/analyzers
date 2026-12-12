using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Sections 4 to 6 of <c>pack</c> in process: two projects whose documents also exist on disk under a temp directory (<c>App</c> with
/// <c>Code.cs</c> and <c>Aaa.cs</c>, <c>Lib</c> with <c>Lib.cs</c>), so that a real git history can sit next to the in-memory solution.
/// <c>Code.cs</c> declares a method of cyclomatic complexity 12 (<c>NA</c>), one of 11 (<c>NB</c>), a type of LCOM4 2, one of LCOM4 1 and a static one;
/// <c>Aaa.cs</c> declares a method of 12 (<c>NFar</c>) and a type of LCOM4 2, and sorts before <c>Code.cs</c>.
/// </summary>
public sealed class PackSectionsHarness : IDisposable
{
    public const string CodePath = "App/Code.cs";

    public const string FarPath = "App/Aaa.cs";

    private const string Manifest = "version: 1\nrules: []\n";

    private readonly AdhocWorkspace _workspace;

    private PackSectionsHarness(TempDirectory directory, AdhocWorkspace workspace, LoadedSolution loaded)
    {
        Directory = directory;
        _workspace = workspace;
        Loaded = loaded;
    }

    internal TempDirectory Directory { get; }

    internal LoadedSolution Loaded { get; }

    /// <summary>
    /// <paramref name="fillerTypes"/> more types of LCOM4 2 in <c>Aaa.cs</c>, all of which sort before <c>NL.Split</c>; additionally <paramref name="touchedFillerTypes"/> types of LCOM4 2 named <c>NL.T00</c> and up in <c>Code.cs</c>, next to <c>NL.Split</c>.
    /// </summary>
    public static async Task<PackSectionsHarness> CreateAsync(int fillerTypes, int touchedFillerTypes, CancellationToken cancellationToken)
    {
        TempDirectory directory = new();
        AdhocWorkspace workspace = new();
        ProjectId lib = ProjectId.CreateNewId("Lib");
        ProjectId app = ProjectId.CreateNewId("App");
        Solution solution = workspace.CurrentSolution;
        solution = AddProject(solution, directory, lib, "Lib", [], [("Lib.cs", LibSource())]);
        solution = AddProject(solution, directory, app, "App", [new ProjectReference(lib)], [("Code.cs", CodeSource(touchedFillerTypes)), ("Aaa.cs", FarSource(fillerTypes))]);

        List<LoadedProject> projects = [];
        foreach (Project project in solution.Projects)
        {
            Compilation compilation = (await project.GetCompilationAsync(cancellationToken))!;
            projects.Add(new LoadedProject(project.Name, project.FilePath!, project.AssemblyName, IsTestProject: false, project.Id, compilation));
        }

        return new PackSectionsHarness(directory, workspace, new LoadedSolution(solution, projects));
    }

    /// <summary>
    /// A repository in the directory: one commit of everything, then <paramref name="changes"/> commits that change <c>Code.cs</c> and <c>Aaa.cs</c> together.
    /// </summary>
    public async Task InitGitAsync(int changes, CancellationToken cancellationToken)
    {
        await ReportFixtures.GitAsync(Directory, cancellationToken, "init", "-q");
        await ReportFixtures.CommitAllAsync(Directory, "initial", cancellationToken);
        for (int i = 1; i <= changes; i++)
        {
            string line = "// change " + i.ToString(CultureInfo.InvariantCulture) + "\n";
            await File.AppendAllTextAsync(Directory.Combine("App", "Code.cs"), line, cancellationToken);
            await File.AppendAllTextAsync(Directory.Combine("App", "Aaa.cs"), line, cancellationToken);
            await ReportFixtures.CommitAllAsync(Directory, "change " + i.ToString(CultureInfo.InvariantCulture), cancellationToken);
        }
    }

    /// <summary>
    /// What <c>pack</c> prints for the given file arguments (repo-relative paths) under <paramref name="budgetTokens"/>.
    /// </summary>
    public async Task<string> PackAsync(int budgetTokens, CancellationToken cancellationToken, params string[] arguments)
    {
        BuildOutcome outcome = await TouchedSetBuilder.BuildAsync(Loaded.Solution, Directory.Path, Directory.Path, arguments, cancellationToken);
        TouchedSet touched = Assert.IsType<BuildOutcome.Ok>(outcome).Set;
        ArchitectureManifest manifest = RulePassHarness.ParseManifest(Manifest);
        string text = await PackOutput.BuildForPackAsync(touched, manifest, new RuleEngine(manifest), Loaded, Directory.Path, budgetTokens, profileMode: false, cancellationToken);
        return text.ReplaceLineEndings("\n");
    }

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Dispose();
    }

    private static string LibSource() => "namespace NLib { public class Helper { } }\n";

    private static string CodeSource(int touchedFillerTypes)
    {
        string fillers = string.Concat(Enumerable.Range(0, touchedFillerTypes).Select(i => SplitType("T" + i.ToString("00", CultureInfo.InvariantCulture))));
        return Complexity("NA", 12)
            + Complexity("NB", 11)
            + "namespace NL\n{\n"
            + "    public class Uses { public NLib.Helper Make() { return new NLib.Helper(); } }\n"
            + SplitType("Split")
            + fillers
            + "    public class Whole\n    {\n        private int _a;\n        private int _b;\n        public int Sum() { return _a + _b; }\n    }\n"
            + "    public static class Util { public static int One() { return 1; } }\n"
            + "}\n";
    }

    private static string FarSource(int fillerTypes)
    {
        string fillers = string.Concat(Enumerable.Range(0, fillerTypes).Select(i => SplitType("F" + i.ToString("00", CultureInfo.InvariantCulture))));
        return Complexity("NFar", 12) + "namespace NFarSplit\n{\n" + SplitType("Split") + "}\nnamespace NFill\n{\n" + fillers + "}\n";
    }

    private static string SplitType(string name)
        => "    public class " + name + "\n    {\n        private int _a;\n        private int _b;\n        public int A() { return _a; }\n        public int B() { return _b; }\n    }\n";

    private static string Complexity(string ns, int cyclomaticComplexity)
    {
        return "namespace " + ns + "\n{\n    public class C\n    {\n        public void M(bool x)\n        {\n"
            + string.Concat(Enumerable.Repeat("            if (x) { }\n", cyclomaticComplexity - 1))
            + "        }\n    }\n}\n";
    }

    private static ProjectInfo NewProject(TempDirectory directory, ProjectId id, string name, IEnumerable<ProjectReference> references)
    {
        return ProjectInfo.Create(
            id,
            VersionStamp.Create(),
            name,
            name,
            LanguageNames.CSharp,
            filePath: directory.Combine(name, name + ".csproj"),
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            projectReferences: references,
            metadataReferences: [InMemorySolution.CoreReference]);
    }

    private static Solution AddProject(
        Solution solution,
        TempDirectory directory,
        ProjectId id,
        string name,
        IEnumerable<ProjectReference> references,
        IReadOnlyList<(string Name, string Text)> files)
    {
        Solution result = solution.AddProject(NewProject(directory, id, name, references));
        foreach ((string file, string text) in files)
        {
            string path = directory.WriteFile(name + "/" + file, text);
            result = result.AddDocument(DocumentId.CreateNewId(id), file, SourceText.From(text), filePath: path);
        }

        return result;
    }
}
