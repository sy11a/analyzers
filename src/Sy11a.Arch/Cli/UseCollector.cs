using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// Walks every non-generated tree of every non-test project, collects uses
// for the rule drafter, edges for cycle detection, and source namespaces
// for the layer builder.
internal static class UseCollector
{
    public static UseCollection Gather(LoadedSolution loaded, CancellationToken cancellationToken)
    {
        List<Use> uses = [];
        List<EdgeUse> edges = [];
        HashSet<string> sourceNamespaces = [with(StringComparer.Ordinal)];

        foreach (LoadedProject project in loaded.Projects)
        {
            if (project.IsTestProject)
            {
                continue;
            }

            ProjectTreeWalker.ForEachNonGeneratedTree(project, loaded, (tree, model) => CollectFromTree(tree, model, uses, edges, sourceNamespaces, cancellationToken), cancellationToken);
        }

        return new UseCollection(uses, edges, [.. sourceNamespaces]);
    }

    private static void CollectFromTree(SyntaxTree tree, SemanticModel model, List<Use> uses, List<EdgeUse> edges, HashSet<string> sourceNamespaces, CancellationToken cancellationToken)
    {
        SyntaxNode root = tree.GetRoot(cancellationToken);
        CollectFromNamespaceDeclarations(root, model, sourceNamespaces, cancellationToken);
        CollectFromTypeDeclarations(root, model, sourceNamespaces, cancellationToken);

        ImmutableArray<Use> walked = UseWalker.Walk(tree, model, cancellationToken);
        foreach (Use use in walked)
        {
            if (string.Equals(use.SourceNamespace, use.Used.TargetNamespace, StringComparison.Ordinal))
            {
                continue;
            }

            uses.Add(use);
            string filePath = use.Location.SourceTree?.FilePath ?? tree.FilePath;
            int position = use.Location.SourceSpan.Start;
            edges.Add(new EdgeUse(use.SourceNamespace, use.Used.TargetNamespace, filePath, position, use.Location));
            if (use.SourceNamespace.Length is 0)
            {
                _ = sourceNamespaces.Add(string.Empty);
            }
        }
    }

    private static void CollectFromNamespaceDeclarations(SyntaxNode root, SemanticModel model, HashSet<string> sourceNamespaces, CancellationToken cancellationToken)
    {
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case NamespaceDeclarationSyntax regular:
                    {
                        INamespaceSymbol? symbol = model.GetDeclaredSymbol(regular, cancellationToken);
                        AddNamespace(sourceNamespaces, symbol);
                        break;
                    }
                case FileScopedNamespaceDeclarationSyntax scoped:
                    {
                        INamespaceSymbol? symbol = model.GetDeclaredSymbol(scoped, cancellationToken);
                        AddNamespace(sourceNamespaces, symbol);
                        break;
                    }
            }
        }
    }

    private static void CollectFromTypeDeclarations(SyntaxNode root, SemanticModel model, HashSet<string> sourceNamespaces, CancellationToken cancellationToken)
    {
        foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model.GetDeclaredSymbol(typeDecl, cancellationToken) is INamedTypeSymbol namedType)
            {
                AddNamespace(sourceNamespaces, namedType.ContainingNamespace);
            }
        }
    }

    private static void AddNamespace(HashSet<string> sourceNamespaces, INamespaceSymbol? symbol)
    {
        if (symbol is null)
        {
            return;
        }

        _ = sourceNamespaces.Add(symbol.IsGlobalNamespace ? string.Empty : symbol.ToDisplayString());
    }
}