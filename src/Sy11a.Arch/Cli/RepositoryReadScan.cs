using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// SYA1004 (#1233): the repository paths the sources one test project runs
// build, each at the place it is built.
//
// A read is a `Path.Combine` / `Path.Join` call, an interpolated string or
// the outermost `+` of a concatenation that builds a repository path
// (`RepositoryPathReader`). The sources are scanned together: a parameter
// holds a repository path when its callers in any of them pass one
// (`RepositoryRootParameters`), and a caller may pass a parameter on, so the
// evidence is gathered until it no longer grows (bounded by MaxRounds).
internal static class RepositoryReadScan
{
    private const int MaxRounds = 8;

    public static List<RepositoryRead> Reads(IReadOnlyList<SyntaxTree> trees, string repositoryRoot, CancellationToken cancellationToken)
    {
        List<SyntaxNode> roots = Roots(trees, repositoryRoot, cancellationToken);
        Dictionary<string, RepositoryReadPath> evidence = [with(StringComparer.Ordinal)];
        List<RepositoryPathReader> readers = Readers(roots, evidence);
        for (int round = 0; round < MaxRounds; round++)
        {
            Dictionary<string, RepositoryReadPath> next = RepositoryRootParameters.Evidence(roots, readers);
            if (next.Count == evidence.Count)
            {
                break;
            }

            evidence = next;
            readers = Readers(roots, evidence);
        }

        return Collect(roots, readers);
    }

    // The sources inside the repository: a source with no path or outside the
    // repository is no test of this repository's.
    private static List<SyntaxNode> Roots(IReadOnlyList<SyntaxTree> trees, string repositoryRoot, CancellationToken cancellationToken)
    {
        List<SyntaxNode> roots = [];
        foreach (SyntaxTree tree in trees)
        {
            if (!string.IsNullOrEmpty(tree.FilePath) && PathHelper.IsUnder(tree.FilePath, repositoryRoot))
            {
                roots.Add(tree.GetRoot(cancellationToken));
            }
        }

        return roots;
    }

    private static List<RepositoryPathReader> Readers(List<SyntaxNode> roots, Dictionary<string, RepositoryReadPath> evidence)
    {
        List<RepositoryPathReader> readers = [];
        foreach (SyntaxNode root in roots)
        {
            readers.Add(new RepositoryPathReader(root, evidence));
        }

        return readers;
    }

    private static List<RepositoryRead> Collect(List<SyntaxNode> roots, List<RepositoryPathReader> readers)
    {
        List<RepositoryRead> reads = [];
        for (int index = 0; index < roots.Count; index++)
        {
            foreach (SyntaxNode node in roots[index].DescendantNodes())
            {
                if (IsPathBuilder(node) && readers[index].Rooted((ExpressionSyntax)node) is { } path)
                {
                    reads.Add(new RepositoryRead(node, roots[index].SyntaxTree.FilePath, path));
                }
            }
        }

        return reads;
    }

    // A `+` that is an operand of another `+`, parenthesized or not.
    private static bool IsInsideConcatenation(SyntaxNode node)
    {
        SyntaxNode? parent = node.Parent;
        while (parent is ParenthesizedExpressionSyntax)
        {
            parent = parent.Parent;
        }

        return parent.IsKind(SyntaxKind.AddExpression);
    }

    // The expressions that build a path: a nested `+` is a piece of the
    // outermost one, not a read of its own.
    private static bool IsPathBuilder(SyntaxNode node)
    {
        return node switch
        {
            InvocationExpressionSyntax invocation => RepositoryPathReader.IsPathJoin(invocation),
            InterpolatedStringExpressionSyntax => true,
            BinaryExpressionSyntax binary => binary.IsKind(SyntaxKind.AddExpression) && !IsInsideConcatenation(binary),
            _ => false,
        };
    }
}
