using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Runtime.InteropServices;
using Sy11a.Gate;

namespace Sy11a.Test.Mutation;

// The namespace that owns a (file, line) pair in a production project
// (case 0002 M4, R-093). Block namespaces nest; a file-scoped
// namespace applies to every member after it. Outside any namespace
// returns the global namespace, the empty string.
internal sealed class NamespaceResolver
{
    private readonly IReadOnlyDictionary<string, IReadOnlyList<Span>> _spansByFile;

    private NamespaceResolver(IReadOnlyDictionary<string, IReadOnlyList<Span>> spansByFile) =>
        _spansByFile = spansByFile;

    public static NamespaceResolver Build(
        IReadOnlyList<(string AbsolutePath, string Text)> sources,
        string repositoryRoot,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        CSharpParseOptions parseOptions = new(LanguageVersion.Latest);
        Dictionary<string, IReadOnlyList<Span>> spansByFile = [with(StringComparer.Ordinal)];
        foreach ((string absolutePath, string text) in sources)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(absolutePath)
                || !Path.IsPathFullyQualified(absolutePath)
                || !PathHelper.IsUnder(absolutePath, repositoryRoot))
            {
                continue;
            }

            string repoRelative = PathHelper.ToRepoRelative(absolutePath, repositoryRoot);
            SourceText sourceText = SourceText.From(text);
            SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText, parseOptions, path: absolutePath, cancellationToken: ct);
            CompilationUnitSyntax compilationUnit = tree.GetCompilationUnitRoot(ct);

            List<Span> spans = [];
            foreach (BaseNamespaceDeclarationSyntax ns in compilationUnit.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>())
            {
                FileLinePositionSpan linePosition = ns.GetLocation().GetLineSpan();
                spans.Add(new Span(
                    StartLine: linePosition.StartLinePosition.Line + 1,
                    EndLine: linePosition.EndLinePosition.Line + 1,
                    Name: ns.Name.ToString()));
            }

            spansByFile[repoRelative] = spans;
        }

        return new NamespaceResolver(spansByFile);
    }

    // The namespace chain (outermost first, joined with `.`) that encloses
    // `line`; the empty string for the global namespace; null when the file is unindexed.
    public string? NamespaceAt(string repoRelativePath, int line)
    {
        ArgumentNullException.ThrowIfNull(repoRelativePath);

        if (!_spansByFile.TryGetValue(repoRelativePath.Replace('\\', '/'), out IReadOnlyList<Span>? spans))
        {
            return null;
        }

        List<Span> containing = [];
        foreach (Span span in spans)
        {
            if (line >= span.StartLine && line <= span.EndLine)
            {
                containing.Add(span);
            }
        }

        if (containing.Count is 0)
        {
            return string.Empty;
        }

        // Outermost first: smaller StartLine first; on a tie, the longer
        // span first.
        containing.Sort(static (a, b) =>
        {
            int byStart = a.StartLine.CompareTo(b.StartLine);
            if (byStart is not 0)
            {
                return byStart;
            }

            return b.EndLine.CompareTo(a.EndLine);
        });

        return string.Join('.', containing.Select(static s => s.Name));
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Span(int StartLine, int EndLine, string Name);
}
