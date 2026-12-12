using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Sy11a.Test;

// Assembles the CSharpCompilation for one project from the inputs
// CscCompilationInputs.From produces (plan 0002 M3, T25b, R-081 / R-082). The
// parse options, the assembly name and the compilation options come straight
// from the inputs; the source texts and the metadata references are produced
// by ProjectCompilations (T25b-2) which owns the file-system reading. Source
// generators are not run: the callers (T25b-4 / T26b) need the syntax tree,
// the symbol model and the diagnostic counts, not an emit. Compile errors are
// tolerated for the same reason; callers inspect Compilation.GetDiagnostics()
// themselves.
internal static class EvidenceCompilation
{
    public static CSharpCompilation Create(
        CscCompilationInputs inputs,
        IReadOnlyList<(string Path, SourceText Text)> sources,
        IReadOnlyList<MetadataReference> references,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(references);

        SyntaxTree[] trees = new SyntaxTree[sources.Count];
        for (int i = 0; i < sources.Count; i++)
        {
            (string path, SourceText text) = sources[i];
            trees[i] = CSharpSyntaxTree.ParseText(text, inputs.ParseOptions, path, ct);
        }

        return CSharpCompilation.Create(inputs.AssemblyName, trees, references, inputs.CompilationOptions);
    }
}
