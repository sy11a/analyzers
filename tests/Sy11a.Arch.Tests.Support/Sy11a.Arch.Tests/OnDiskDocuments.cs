using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Arch.Tests;

/// <summary>
/// An in-memory project <c>App</c> whose documents also exist on disk under a temp directory, as <c>pack</c> asks a file argument to exist.
/// </summary>
public static class OnDiskDocuments
{
    internal static Solution Add(AdhocWorkspace workspace, TempDirectory directory, IReadOnlyList<(string Name, string Text)> files)
    {
        ProjectId projectId = ProjectId.CreateNewId("App");
        Solution solution = workspace.CurrentSolution.AddProject(NewProject(projectId));
        foreach ((string name, string text) in files)
        {
            string path = directory.WriteFile(name, text);
            solution = solution.AddDocument(DocumentId.CreateNewId(projectId), name, SourceText.From(text), filePath: path);
        }

        return solution;
    }

    private static ProjectInfo NewProject(ProjectId projectId)
    {
        return ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "App",
            "App",
            LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: [InMemorySolution.CoreReference]);
    }
}
