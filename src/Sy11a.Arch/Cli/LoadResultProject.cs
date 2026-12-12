namespace Sy11a.Arch.Cli;

// One loaded project of the load result (#1369 S2b). Id is the child's
// own number for the project (project references name it); ProjectFile,
// OutputFile and GeneratedFilesDirectory index the path table. Parse and
// Compile are null only for a non-C# project, which the reader refuses
// (#1317). IsTestProject is not carried: the parent derives it from the
// analyzer config documents, as the in-process load does.
internal sealed record LoadResultProject(
    int Id,
    string Name,
    string Language,
    int ProjectFile,
    string AssemblyName,
    int? OutputFile,
    int? GeneratedFilesDirectory,
    LoadResultParseOptions? Parse,
    LoadResultCompileOptions? Compile,
    IReadOnlyList<LoadResultDocument> Documents,
    IReadOnlyList<LoadResultDocument> AdditionalDocuments,
    IReadOnlyList<LoadResultDocument> AnalyzerConfigDocuments,
    IReadOnlyList<LoadResultMetadataReference> MetadataReferences,
    IReadOnlyList<LoadResultProjectReference> ProjectReferences,
    IReadOnlyList<LoadResultGeneratedDocument> Generated,
    LoadResultEvaluation Evaluation);
