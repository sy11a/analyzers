using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Mutation;

// One production project compiled with the parsed sources and references it
// runs against, looked up by `(path, line)` for the method body the line
// belongs to (case 0002 M4, T43, R-091). Pure: Build takes the texts and
// references of every source it needs, and never reads or writes the file
// system itself; the path arguments are repo-relative or absolute strings it
// passes to ChangedMethodFinder untouched. The compilation is built as a DLL
// and never emitted — it exists so Roslyn can resolve the project's own
// types, which ChangedMethodFinder then walks. The C# language version is
// passed as a string (the project file's `<LangVersion>`) and parsed here
// with `LanguageVersionFacts.TryParse`; null or unparseable values fall
// back to `LanguageVersion.Latest`.
//
// The cyclomatic complexity comes from Sy11a.Metrics over the operation tree;
// package types that do not resolve can lower it, and that is acceptable for
// an advisory ranking (spec clarification 2026-10-13).
internal sealed class MethodComplexityIndex
{
    private readonly IReadOnlyList<ChangedMethod> _methods;

    private MethodComplexityIndex(IReadOnlyList<ChangedMethod> methods) => _methods = methods;

    public static MethodComplexityIndex Build(
        IReadOnlyList<(string AbsolutePath, string Text)> sources,
        IReadOnlyList<MetadataReference> references,
        string? langVersion,
        string repositoryRoot,
        ChangedLines changed,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(changed);

        LanguageVersion languageVersion = ParseLanguageVersion(langVersion);
        CSharpParseOptions parseOptions = new(languageVersion);
        SyntaxTree[] trees = ParseTrees(sources, parseOptions, ct);
        CSharpCompilation compilation = CreateCompilation(trees, references);

        IReadOnlyList<ChangedMethod> methods = ChangedMethodFinder.Find(compilation, repositoryRoot, changed, ct);
        return new MethodComplexityIndex(methods);
    }

    // The `TryParse` / `Latest` fallback described above: null, blank or
    // unparseable values all end up as `LanguageVersion.Latest`.
    private static LanguageVersion ParseLanguageVersion(string? langVersion)
    {
        return !string.IsNullOrWhiteSpace(langVersion)
            && LanguageVersionFacts.TryParse(langVersion, out LanguageVersion parsed)
                ? parsed
                : LanguageVersion.Latest;
    }

    private static SyntaxTree[] ParseTrees(
        IReadOnlyList<(string AbsolutePath, string Text)> sources,
        CSharpParseOptions parseOptions,
        CancellationToken ct)
    {
        SyntaxTree[] trees = new SyntaxTree[sources.Count];
        for (int i = 0; i < sources.Count; i++)
        {
            (string path, string text) = sources[i];
            SourceText sourceText = SourceText.From(text);
            trees[i] = CSharpSyntaxTree.ParseText(sourceText, parseOptions, path: path, cancellationToken: ct);
        }

        return trees;
    }

    private static CSharpCompilation CreateCompilation(SyntaxTree[] trees, IReadOnlyList<MetadataReference> references)
    {
        CSharpCompilationOptions compilationOptions = new(OutputKind.DynamicallyLinkedLibrary);
        return CSharpCompilation.Create(
            "MutationMethodComplexity",
            trees,
            references,
            compilationOptions);
    }

    // The cyclomatic complexity of the innermost method whose body covers
    // `line` in `repoRelativePath`. The path is normalised the same way
    // ChangedMethodFinder does (forward slashes) before the ordinal compare,
    // so a caller passing either form picks up the same method. Innermost is
    // the smallest span — the smallest `BodyEndLine - BodyStartLine` — and on
    // a tie the latest `BodyStartLine`, the second criterion a strict
    // ordering needs because two bodies with the same length can nest at
    // different points in the file. Returns 0 when nothing covers the line,
    // which is the cap on the score for a mutant outside every known body.
    public int ComplexityAt(string repoRelativePath, int line)
    {
        ArgumentNullException.ThrowIfNull(repoRelativePath);

        string path = repoRelativePath.Replace('\\', '/');
        ChangedMethod? best = null;
        int bestSpan = int.MaxValue;
        int bestStart = 0;
        foreach (ChangedMethod method in _methods)
        {
            if (!string.Equals(method.Path, path, StringComparison.Ordinal))
            {
                continue;
            }

            if (line < method.BodyStartLine || line > method.BodyEndLine)
            {
                continue;
            }

            int span = method.BodyEndLine - method.BodyStartLine;
            if (span > bestSpan)
            {
                continue;
            }

            if (span == bestSpan && method.BodyStartLine <= bestStart)
            {
                continue;
            }

            best = method;
            bestSpan = span;
            bestStart = method.BodyStartLine;
        }

        return best?.CyclomaticComplexity ?? 0;
    }
}
