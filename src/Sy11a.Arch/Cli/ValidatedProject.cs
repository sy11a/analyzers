using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Arch.Cli;

// One project of a validated load result (#1369 S2b): everything
// SolutionRebuilder needs, already checked and with the Roslyn options
// built, so the rebuild reads nothing of the raw result.
internal sealed record ValidatedProject(
    int Id,
    string Name,
    string AssemblyName,
    string ProjectFile,
    string? OutputFile,
    string? GeneratedFilesDirectory,
    CSharpParseOptions ParseOptions,
    CSharpCompilationOptions CompilationOptions,
    IReadOnlyList<ValidatedDocument> Documents,
    IReadOnlyList<ValidatedDocument> AdditionalDocuments,
    IReadOnlyList<ValidatedDocument> AnalyzerConfigDocuments,
    IReadOnlyList<ValidatedMetadataReference> MetadataReferences,
    IReadOnlyList<ValidatedProjectReference> ProjectReferences,
    IReadOnlyList<ReplayedSource> Generated);
