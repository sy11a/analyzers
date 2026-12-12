using Microsoft.CodeAnalysis;

namespace Sy11a.Arch.Cli;

// The ProjectInfo of one validated project (#1369 S2b): documents,
// additional and analyzer config documents through RecordingFileTextLoader
// (the analyzer config documents make AnalyzerConfigOptionsProvider answer
// generated_code and build_property.* as in the in-process load), metadata
// references as metadata only (RebuildMetadataReferences: each file read
// once per rebuild by MetadataReference.CreateFromFile, nothing is loaded as
// code), the options the validator built, and exactly one
// analyzer reference, the GeneratorReplayReference.
internal static class RebuiltProjectInfo
{
    public static ProjectInfo Create(ValidatedProject project, ProjectId id, IReadOnlyDictionary<int, ProjectId> ids, RebuildMetadataReferences references, RebuildReadFailures failures)
    {
        List<MetadataReference> metadata = [.. project.MetadataReferences.Select(reference => references.Get(reference, project.Name))];

        CompilationOutputInfo output = default(CompilationOutputInfo)
            .WithAssemblyPath(project.OutputFile)
            .WithGeneratedFilesOutputDirectory(project.GeneratedFilesDirectory);
        return ProjectInfo.Create(
                id,
                VersionStamp.Default,
                project.Name,
                project.AssemblyName,
                LanguageNames.CSharp,
                filePath: project.ProjectFile,
                outputFilePath: project.OutputFile,
                compilationOptions: project.CompilationOptions,
                parseOptions: project.ParseOptions,
                documents: Documents(project.Documents, id, SourceCodeKind.Regular, failures),
                projectReferences: project.ProjectReferences.Select(reference => new ProjectReference(ids[reference.ProjectId], reference.Aliases, reference.EmbedInteropTypes)),
                metadataReferences: metadata,
                analyzerReferences: [GeneratorReplayReference.Create(project.Generated)],
                additionalDocuments: Documents(project.AdditionalDocuments, id, SourceCodeKind.Regular, failures))
            .WithAnalyzerConfigDocuments(Documents(project.AnalyzerConfigDocuments, id, SourceCodeKind.Regular, failures))
            .WithCompilationOutputInfo(in output);
    }

    private static List<DocumentInfo> Documents(IReadOnlyList<ValidatedDocument> documents, ProjectId id, SourceCodeKind kind, RebuildReadFailures failures)
    {
        List<DocumentInfo> infos = [];
        foreach (ValidatedDocument document in documents)
        {
            infos.Add(DocumentInfo.Create(
                DocumentId.CreateNewId(id, document.Path),
                Path.GetFileName(document.Path),
                folders: document.Folders,
                sourceCodeKind: kind,
                loader: new RecordingFileTextLoader(document.Path, failures),
                filePath: document.Path));
        }

        return infos;
    }
}
