using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Reads the recorded Csc inputs and turns them into a CSharpCompilation, one
// per project (plan 0002 M3, T25b, R-081 / R-082). T25b-4 uses it for
// production projects, T26b for test projects, M4's `mutate` ranking later —
// nothing is wired into CheckCommand in this task. The result is cached per
// normalised absolute project path (null included), so a project that the
// index does not know about returns null without adding a problem (the caller
// decides what "no Csc evidence" means; nothing is reported as SYT-RUN).
// A read or a metadata-load failure on any source or reference file adds one
// SYT-RUN tool problem (the message names the failing file) and the project
// returns null — the cache still records the null so a repeated call does
// not re-report. The instance owns the `AssemblyMetadata` of every reference
// it loads and must be disposed after the last compilation it returned is used.
internal sealed class ProjectCompilations : IDisposable
{
    private readonly CscEvidenceIndex _index;
    private readonly string _repositoryRoot;
    private readonly List<ToolProblem> _problems;
    private readonly Dictionary<string, CSharpCompilation?> _cache = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, AssemblyMetadata> _referenceMetadata = [with(StringComparer.Ordinal)];

    public ProjectCompilations(CscEvidenceIndex index, string repositoryRoot, List<ToolProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(problems);

        _index = index;
        _repositoryRoot = repositoryRoot;
        _problems = problems;
    }

    public CSharpCompilation? Get(string projectPath, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projectPath);

        string key = PathHelper.NormalizeAbsolute(projectPath);
        if (_cache.TryGetValue(key, out CSharpCompilation? cached))
        {
            return cached;
        }

        CSharpCompilation? result;
        if (!_index.TryGet(key, out CscEvidence? evidence))
        {
            result = null;
        }
        else
        {
            result = BuildOne(evidence, ct);
        }

        _cache[key] = result;
        return result;
    }

    private CSharpCompilation? BuildOne(CscEvidence evidence, CancellationToken ct)
    {
        CscCompilationInputs inputs = CscCompilationInputs.From(evidence);

        List<(string Path, SourceText Text)> sources = [];
        foreach (string path in inputs.SourcePaths)
        {
            (string Path, SourceText Text)? source = TryReadSource(path, evidence);
            if (source is null)
            {
                return null;
            }

            sources.Add(source.Value);
        }

        List<MetadataReference> references = [];
        foreach (CscReference reference in inputs.References)
        {
            MetadataReference? metadata = TryCreateReference(reference, evidence);
            if (metadata is null)
            {
                return null;
            }

            references.Add(metadata);
        }

        return EvidenceCompilation.Create(inputs, sources, references, ct);
    }

    // The Csc-recorded `Sources` paths are absolute (CscCompilationInputs.From
    // resolves them against the project directory). The read uses FileShare.ReadWrite
    // so the file can stay open for other readers (csc opens sources the same way);
    // SourceText.From(stream) lets Roslyn detect a BOM and fall back to UTF-8 — the
    // file-system read is otherwise plain bytes.
    private (string Path, SourceText Text)? TryReadSource(string path, CscEvidence evidence)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            SourceText text = SourceText.From(stream);
            return (path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            ReportLoadProblem(evidence, path, ex);
            return null;
        }
    }

    // AssemblyMetadata.CreateFromFile loads the whole image; with N projects and
    // ~160 framework references that would otherwise be read N times. One metadata
    // instance per file is shared across every project; GetReference then produces
    // a per-project MetadataReference that carries the project's aliases.
    private MetadataReference? TryCreateReference(CscReference reference, CscEvidence evidence)
    {
        try
        {
            if (!_referenceMetadata.TryGetValue(reference.Path, out AssemblyMetadata? metadata))
            {
                metadata = AssemblyMetadata.CreateFromFile(reference.Path);
                _referenceMetadata[reference.Path] = metadata;
            }

            return metadata.GetReference(aliases: reference.Aliases);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or BadImageFormatException
                or ArgumentException)
        {
            ReportLoadProblem(evidence, reference.Path, ex);
            return null;
        }
    }

    // One SYT-RUN per failing project (caller caches the null). The message
    // names the project and the failing file as repo-relative paths so it
    // reads against the operator's view; an out-of-repo file falls back to
    // the absolute path because PathHelper.ToRepoRelative leaves it alone.
    private void ReportLoadProblem(CscEvidence evidence, string file, Exception ex)
    {
        string project = PathHelper.ToRepoRelative(evidence.ProjectPath, _repositoryRoot);
        string path = PathHelper.ToRepoRelative(file, _repositoryRoot);
        _problems.Add(new ToolProblem(
            "SYT-RUN",
            $"could not load the compiler inputs of {project}: {path}: {ex.Message}"));
    }

    // Disposes every cached `AssemblyMetadata` (one per reference file) and clears the cache. Idempotent.
    public void Dispose()
    {
        foreach (AssemblyMetadata metadata in _referenceMetadata.Values)
        {
            metadata.Dispose();
        }

        _referenceMetadata.Clear();
    }
}