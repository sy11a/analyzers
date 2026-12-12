using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// One project of the load result, checked (#1369 S2b, plan section 1.3):
// its names, its language (#1317: a non-C# project is refused, SY-LOAD, with
// the wording of the in-process refusal), its options, its files under the
// allowed roots, its generated documents and its evaluation. The structure
// across projects (ids, references, cycles, completeness) is
// LoadResultValidator's.
internal static class LoadResultProjectCheck
{
    public static ValidatedProject Project(LoadResultProject project, LoadResultPathTable paths, ref long generatedChars)
    {
        string name = LoadResultText.Name(project.Name, "a project name");
        string shown = ShownText.Neutralise(name);
        string projectFile = paths.Placed(project.ProjectFile, $"the project file of {shown}", LoadResultPathScope.Repository, file: true);
        string language = LoadResultText.Name(project.Language, $"the language of {shown}");
        if (!string.Equals(language, LanguageNames.CSharp, StringComparison.Ordinal))
        {
            throw LoadResultRefusedException.Load($"Cannot open project '{ShownText.Neutralise(projectFile)}' because the language '{ShownText.Neutralise(language)}' is not supported");
        }

        CSharpParseOptions parse = LoadResultOptions.Parse(project.Parse, shown);
        CSharpCompilationOptions compile = LoadResultOptions.Compile(project.Compile, shown);
        return new ValidatedProject(
            Id: project.Id,
            Name: name,
            AssemblyName: LoadResultText.Name(project.AssemblyName, $"the assembly name of {shown}"),
            ProjectFile: projectFile,
            OutputFile: project.OutputFile is { } output ? paths.Spelled(output, $"the output file of {shown}") : null,
            GeneratedFilesDirectory: project.GeneratedFilesDirectory is { } generated ? paths.Spelled(generated, $"the generated files directory of {shown}") : null,
            ParseOptions: parse,
            CompilationOptions: compile,
            Documents: Documents(project.Documents, paths, $"a document of {shown}"),
            AdditionalDocuments: Documents(project.AdditionalDocuments, paths, $"an additional document of {shown}"),
            AnalyzerConfigDocuments: Documents(project.AnalyzerConfigDocuments, paths, $"an analyzer config document of {shown}"),
            MetadataReferences: MetadataReferences(project.MetadataReferences, paths, shown),
            ProjectReferences: ProjectReferences(project.ProjectReferences, shown),
            Generated: LoadResultGenerated.Replayed(project.Generated, shown, ref generatedChars));
    }

    private static List<ValidatedDocument> Documents(IReadOnlyList<LoadResultDocument>? documents, LoadResultPathTable paths, string what)
    {
        return LoadResultText.Each(documents, what + " list", LoadResultBounds.MaxDocumentsPerProject, what, document => new ValidatedDocument(
            paths.Placed(document.Path, what, LoadResultPathScope.ToolInputs, file: true),
            [.. LoadResultText.List(document.Folders, $"the folders of {what}", LoadResultBounds.MaxFolders).Select(folder => LoadResultText.Name(folder, $"a folder of {what}"))]));
    }

    private static List<ValidatedMetadataReference> MetadataReferences(IReadOnlyList<LoadResultMetadataReference>? references, LoadResultPathTable paths, string project)
    {
        string what = $"a metadata reference of {project}";
        return LoadResultText.Each(references, $"the metadata references of {project}", LoadResultBounds.MaxMetadataReferencesPerProject, what, reference => new ValidatedMetadataReference(
            paths.Placed(reference.Path, what, LoadResultPathScope.ToolInputs, file: true),
            Aliases(reference.Aliases, what),
            reference.EmbedInteropTypes));
    }

    private static List<ValidatedProjectReference> ProjectReferences(IReadOnlyList<LoadResultProjectReference>? references, string project)
    {
        string what = $"a project reference of {project}";
        return LoadResultText.Each(references, $"the project references of {project}", LoadResultBounds.MaxProjectReferencesPerProject, what, reference => new ValidatedProjectReference(
            reference.ProjectId,
            Aliases(reference.Aliases, what),
            reference.EmbedInteropTypes));
    }

    // An extern alias must be an identifier, as the compiler requires.
    private static ImmutableArray<string> Aliases(IReadOnlyList<string>? aliases, string what)
    {
        ImmutableArray<string>.Builder checkedAliases = ImmutableArray.CreateBuilder<string>();
        foreach (string alias in LoadResultText.List(aliases, $"the aliases of {what}", LoadResultBounds.MaxAliases))
        {
            checkedAliases.Add(SyntaxFacts.IsValidIdentifier(LoadResultText.Name(alias, $"an alias of {what}"))
                ? alias
                : throw LoadResultRefusedException.Sandbox($"{what} has the alias {LoadResultText.Shown(alias, "an alias")}, which is not an identifier"));
        }

        return checkedAliases.ToImmutable();
    }
}
