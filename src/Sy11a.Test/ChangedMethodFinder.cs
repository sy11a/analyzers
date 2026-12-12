using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Metrics;

namespace Sy11a.Test;

// Walks the syntax trees of one compilation and returns the changed members
// the gate needs for R-081 / R-082 (T25b). A constructor's span starts at its
// initializer. A file's top-level statements count as one method, named
// "<top-level statements>". The change detection uses
// ChangedLines.TouchesOrDeletesWithin against the body's 1-based inclusive
// line span, so a method whose body did not change is skipped (R-070); a
// method whose only change is deleted lines still counts, because the query
// also fires on a deletion point sitting inside the body's lines. One
// MetricsContext per call, built lazily on the first changed tree: a
// compilation with no changed tree never builds one. Local functions and
// lambdas are not members of their own: Sy11a.Metrics computes a member's
// complexity over the member's whole operation tree (GetOperation on the
// member node), and lambda and local-function operations are inside it, so
// they count in the containing method, as in CA1502.
internal static class ChangedMethodFinder
{
    public static IReadOnlyList<ChangedMethod> Find(
        Compilation compilation,
        string repositoryRoot,
        ChangedLines changed,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(changed);

        List<ChangedMethod> result = [];
        MetricsContext? context = null;
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            ct.ThrowIfCancellationRequested();
            string filePath = tree.FilePath;
            if (string.IsNullOrEmpty(filePath) || !Path.IsPathFullyQualified(filePath))
            {
                continue;
            }

            if (!PathHelper.IsUnder(filePath, repositoryRoot))
            {
                continue;
            }

            string path = PathHelper.ToRepoRelative(filePath, repositoryRoot);
            if (!changed.IsChanged(path))
            {
                continue;
            }

            CompilationUnitSyntax compilationUnit = tree.GetCompilationUnitRoot(ct);
            context ??= new MetricsContext(compilation, ct);
            SemanticModel semanticModel = compilation.GetSemanticModel(tree);
            CollectMembers(compilationUnit, semanticModel, context, path, changed, result, ct);
            TryAddTopLevelStatements(semanticModel, compilationUnit, context, path, changed, result, ct);
        }

        SortByPathBodyThenName(result);
        return result;
    }

    // Path → BodyStartLine → Name, all ordinal; MethodRiskReport's dedup key
    // uses the same priority, so equal-key entries stay adjacent.
    private static void SortByPathBodyThenName(List<ChangedMethod> result)
    {
        result.Sort(static (a, b) =>
        {
            int path = string.CompareOrdinal(a.Path, b.Path);
            if (path is not 0)
            {
                return path;
            }

            int body = a.BodyStartLine.CompareTo(b.BodyStartLine);
            if (body is not 0)
            {
                return body;
            }

            return string.CompareOrdinal(a.Name, b.Name);
        });
    }

    // DescendantNodes descends namespaces, types, and members, but stops at
    // the boundary the gate cares about: the predicate blocks BlockSyntax
    // and ArrowExpressionClauseSyntax, so the walk no longer visits every
    // expression inside a method body. Primary constructors
    // (`class A(int x) : B(x ?? 0)`) are deliberately not handled: their
    // declaration is the whole type, so Sy11a.Metrics would not give the CC
    // of the base-list arguments alone. Local functions and lambdas are not
    // surfaced as their own member either: Sy11a.Metrics computes a member's
    // complexity over the member's whole operation tree (GetOperation on the
    // member node), and lambda and local-function operations are inside it,
    // so they count in the containing method, as in CA1502.
    private static void CollectMembers(
        CompilationUnitSyntax root,
        SemanticModel semanticModel,
        MetricsContext context,
        string path,
        ChangedLines changed,
        List<ChangedMethod> result,
        CancellationToken ct)
    {
        foreach (SyntaxNode node in root.DescendantNodes(static n => n is not (BlockSyntax or ArrowExpressionClauseSyntax)))
        {
            ct.ThrowIfCancellationRequested();
            switch (node)
            {
                case BaseMethodDeclarationSyntax method:
                    {
                        TryAdd(method, method.Body ?? (SyntaxNode?)method.ExpressionBody, semanticModel, context, path, changed, result, ct);
                        break;
                    }

                case AccessorDeclarationSyntax accessor:
                    {
                        TryAdd(accessor, accessor.Body ?? (SyntaxNode?)accessor.ExpressionBody, semanticModel, context, path, changed, result, ct);
                        break;
                    }

                case PropertyDeclarationSyntax property when property.ExpressionBody is not null:
                    {
                        TryAddProperty(property, property.ExpressionBody, semanticModel, context, path, changed, result, ct);
                        break;
                    }

                case IndexerDeclarationSyntax indexer when indexer.ExpressionBody is not null:
                    {
                        TryAddIndexer(indexer, indexer.ExpressionBody, semanticModel, context, path, changed, result, ct);
                        break;
                    }
            }
        }
    }

    // A constructor's span starts at its initializer; everything else starts at
    // the body. A constructor whose body and expression body are both null while
    // the initializer is set is intentionally not handled here.
    private static (int Start, int End) MemberBodySpan(SyntaxNode member, SyntaxNode body)
    {
        (int Start, int End) span = LineSpan(body);
        if (member is ConstructorDeclarationSyntax { Initializer: not null } ctor)
        {
            span.Start = LineSpan(ctor.Initializer).Start;
        }

        return span;
    }

    // Resolves the symbol from the member syntax, computes the body span, and
    // appends a ChangedMethod when the body line range touches the change
    // (R-070; TouchesOrDeletesWithin covers both ranges and pure-deletion
    // points). The line comes from the syntax itself - the identifier for
    // methods, constructors, destructors, and properties, the `this` keyword
    // for indexers, the operator token for operators, the converted type for
    // conversion operators, the accessor keyword for accessors - the same way
    // the property and indexer paths do, so two accessors on the same line
    // pick up their own lines instead of fighting for the symbol's first
    // declared location.
    private static void TryAdd(
        SyntaxNode node,
        SyntaxNode? body,
        SemanticModel semanticModel,
        MetricsContext context,
        string path,
        ChangedLines changed,
        List<ChangedMethod> result,
        CancellationToken ct)
    {
        if (body is null)
        {
            return;
        }

        if (semanticModel.GetDeclaredSymbol(node, ct) is not IMethodSymbol symbol)
        {
            return;
        }

        (int bodyStart, int bodyEnd) = MemberBodySpan(node, body);
        if (!changed.TouchesOrDeletesWithin(path, bodyStart, bodyEnd))
        {
            return;
        }

        int line = LineOfDeclaration(node);
        int cc = CodeMetricData.Compute(symbol, context).CyclomaticComplexity;
        result.Add(new ChangedMethod(path, symbol.ToDisplayString(), line, bodyStart, bodyEnd, cc));
    }

    // The declared-identifier line per member kind. Methods, constructors,
    // and destructors use the identifier; accessors use the accessor keyword
    // (`get`/`set`/`init`/`add`/`remove`); conversion operators use the
    // converted type (the symbol's display name); operators use the operator
    // token; everything else falls back to the node's first line.
    private static int LineOfDeclaration(SyntaxNode node)
    {
        return node switch
        {
            AccessorDeclarationSyntax accessor => LineOf(accessor.Keyword.GetLocation()),
            MethodDeclarationSyntax m => LineOf(m.Identifier.GetLocation()),
            ConstructorDeclarationSyntax c => LineOf(c.Identifier.GetLocation()),
            DestructorDeclarationSyntax d => LineOf(d.Identifier.GetLocation()),
            ConversionOperatorDeclarationSyntax co => LineOf(co.Type.GetLocation()),
            OperatorDeclarationSyntax op => LineOf(op.OperatorToken.GetLocation()),
            _ => LineOf(node.GetLocation()),
        };
    }

    // Expression-bodied property: the body is the expression, and the symbol
    // the rule uses is the property's GetMethod (the compiler-generated
    // accessor the expression body implements). The line is the property's
    // identifier — the GetMethod symbol is compiler-generated and would not
    // point at the property's source.
    private static void TryAddProperty(
        PropertyDeclarationSyntax property,
        ArrowExpressionClauseSyntax body,
        SemanticModel semanticModel,
        MetricsContext context,
        string path,
        ChangedLines changed,
        List<ChangedMethod> result,
        CancellationToken ct)
    {
        if (semanticModel.GetDeclaredSymbol(property, ct) is not IPropertySymbol propertySymbol)
        {
            return;
        }

        if (propertySymbol.GetMethod is not { } symbol)
        {
            return;
        }

        (int bodyStart, int bodyEnd) = LineSpan(body);
        if (!changed.TouchesOrDeletesWithin(path, bodyStart, bodyEnd))
        {
            return;
        }

        int cc = CodeMetricData.Compute(symbol, context).CyclomaticComplexity;
        result.Add(new ChangedMethod(path, symbol.ToDisplayString(), LineOf(property.Identifier.GetLocation()), bodyStart, bodyEnd, cc));
    }

    // Expression-bodied indexer: same as the property, with `this` as the
    // identifier line (the indexer's first keyword is `this`; the
    // parameter list follows it).
    private static void TryAddIndexer(
        IndexerDeclarationSyntax indexer,
        ArrowExpressionClauseSyntax body,
        SemanticModel semanticModel,
        MetricsContext context,
        string path,
        ChangedLines changed,
        List<ChangedMethod> result,
        CancellationToken ct)
    {
        if (semanticModel.GetDeclaredSymbol(indexer, ct) is not IPropertySymbol propertySymbol)
        {
            return;
        }

        if (propertySymbol.GetMethod is not { } symbol)
        {
            return;
        }

        (int bodyStart, int bodyEnd) = LineSpan(body);
        if (!changed.TouchesOrDeletesWithin(path, bodyStart, bodyEnd))
        {
            return;
        }

        int cc = CodeMetricData.Compute(symbol, context).CyclomaticComplexity;
        result.Add(new ChangedMethod(path, symbol.ToDisplayString(), LineOf(indexer.ThisKeyword.GetLocation()), bodyStart, bodyEnd, cc));
    }

    // A file with global statements carries a synthesized <Main>$ entry point.
    // The symbol comes from this tree's SemanticModel.GetDeclaredSymbol on the
    // compilation unit (the CSharpExtensions overload), tying it to this file.
    // Span is the first to the last global statement; line is the first.
    private static void TryAddTopLevelStatements(
        SemanticModel semanticModel,
        CompilationUnitSyntax root,
        MetricsContext context,
        string path,
        ChangedLines changed,
        List<ChangedMethod> result,
        CancellationToken ct)
    {
        List<GlobalStatementSyntax> globals = [.. root.Members.OfType<GlobalStatementSyntax>()];
        if (globals.Count is 0 || semanticModel.GetDeclaredSymbol(root, ct) is not { } entryPoint)
        {
            return;
        }

        int bodyStart = LineSpan(globals[0]).Start;
        int bodyEnd = LineSpan(globals[^1]).End;
        if (!changed.TouchesOrDeletesWithin(path, bodyStart, bodyEnd))
        {
            return;
        }

        int cc = CodeMetricData.Compute(entryPoint, context).CyclomaticComplexity;
        result.Add(new ChangedMethod(path, "<top-level statements>", bodyStart, bodyStart, bodyEnd, cc));
    }

    private static (int Start, int End) LineSpan(SyntaxNode node)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        return (Start: span.StartLinePosition.Line + 1, End: span.EndLinePosition.Line + 1);
    }

    private static int LineOf(Location location) => location.GetLineSpan().StartLinePosition.Line + 1;
}