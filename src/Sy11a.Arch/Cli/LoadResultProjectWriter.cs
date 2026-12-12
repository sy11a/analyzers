using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Arch.Cli;

// One project of the load result, as the child writes it (#1369 S2b):
// compiled here, so the generators run in the child and only here (#1377;
// LoadResultGeneratedWriter records their output). A non-C# project is
// written with its language and no options; the parent refuses it (#1317).
// A project GeneratorFreeProjects names is written uncompiled: its options,
// no public key and no generated document, what its compile would give.
internal static class LoadResultProjectWriter
{
    public static async Task<LoadResultProject> WriteAsync(Project project, IReadOnlyDictionary<ProjectId, int> ids, LoadResultPathInterner paths, LoadResultEvaluationRecorder evaluation, CancellationToken cancellationToken)
    {
        Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
        LoadResultParseOptions? parse = compilation is not null && project.ParseOptions is CSharpParseOptions parseOptions ? LoadResultOptionsWriter.Parse(parseOptions) : null;
        LoadResultCompileOptions? compile = compilation is not null && project.CompilationOptions is CSharpCompilationOptions compileOptions ? LoadResultOptionsWriter.Compile(compileOptions, compilation.Assembly.Identity.PublicKey) : null;
        List<LoadResultGeneratedDocument> generated = await LoadResultGeneratedWriter.CollectAsync(project, cancellationToken).ConfigureAwait(false);
        return Write(project, ids, paths, evaluation, (parse, compile, generated));
    }

    public static LoadResultProject WriteUncompiled(Project project, IReadOnlyDictionary<ProjectId, int> ids, LoadResultPathInterner paths, LoadResultEvaluationRecorder evaluation)
    {
        CSharpParseOptions parseOptions = project.ParseOptions as CSharpParseOptions ?? throw new InvalidOperationException($"the uncompiled project {project.Name} has no C# parse options (#1369)");
        CSharpCompilationOptions compileOptions = project.CompilationOptions as CSharpCompilationOptions ?? throw new InvalidOperationException($"the uncompiled project {project.Name} has no C# compilation options (#1369)");
        return Write(project, ids, paths, evaluation, (LoadResultOptionsWriter.Parse(parseOptions), LoadResultOptionsWriter.Compile(compileOptions, []), []));
    }

    private static LoadResultProject Write(Project project, IReadOnlyDictionary<ProjectId, int> ids, LoadResultPathInterner paths, LoadResultEvaluationRecorder evaluation, (LoadResultParseOptions? Parse, LoadResultCompileOptions? Compile, List<LoadResultGeneratedDocument> Generated) compiled)
    {
        string projectFile = project.FilePath ?? throw new InvalidOperationException($"the loaded project {project.Name} has no file path (#1369)");
        return new LoadResultProject(
            Id: ids[project.Id],
            Name: project.Name,
            Language: project.Language,
            ProjectFile: paths.Add(projectFile),
            AssemblyName: project.AssemblyName,
            OutputFile: project.OutputFilePath is { } output ? paths.Add(output) : null,
            GeneratedFilesDirectory: project.CompilationOutputInfo.GeneratedFilesOutputDirectory is { } directory ? paths.Add(directory) : null,
            Parse: compiled.Parse,
            Compile: compiled.Compile,
            Documents: LoadResultReferenceWriter.Documents(project.Documents, paths),
            AdditionalDocuments: LoadResultReferenceWriter.Documents(project.AdditionalDocuments, paths),
            AnalyzerConfigDocuments: LoadResultReferenceWriter.Documents(project.AnalyzerConfigDocuments, paths),
            MetadataReferences: LoadResultReferenceWriter.Metadata(project, paths),
            ProjectReferences: LoadResultReferenceWriter.Projects(project, ids),
            Generated: compiled.Generated,
            Evaluation: evaluation.Record(projectFile));
    }
}
