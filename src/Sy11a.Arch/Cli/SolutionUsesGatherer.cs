using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// One pass over every tree of every project, building what the six rule
// passes need:
//
//   - `ProjectData` per project: used assembly names (every tree; test and
//     generated included for SYA1001), declared source namespaces and type
//     ids (non-test, non-generated), and own generated namespaces
//     (non-test, generated trees only, filtered by #633 to G != "" and G
//     rooted at the project's AssemblyName or one of its non-generated
//     declared namespaces) used only as SYA1002 targets and SYA1101 union
//     members.
//   - `CycleEdges`: the namespace edges `UseCollector` would record (non-test
//     projects, non-generated trees, cross-namespace only), annotated with
//     the owning project's assembly name (for SYA1003's multi-project filter).
//   - `SourceNamespaces`: the solution-wide union of declared namespaces
//     (namespace declarations and the containing namespace of every declared
//     type, including the global namespace as "") and the source namespaces
//     of uses, for non-test, non-generated trees only, augmented with each
//     project's own generated namespaces (filtered as above, #633). SYA1101
//     tests layer and module patterns against this union so a layer naming
//     a code-only or own-generated namespace does not get a wrong SYA1101.
//
// `RuleEngine.Decide` runs once per non-test, non-generated use with
// `reportDebtOnly: true` so the engine has its full HitRules and
// HitDebtTargets for SYA1102/SYA1103 (the engine sees same-namespace uses
// too, unlike the cycle edge list) and each recorded cycle edge use carries
// whether this use's decision was debt-only (profile mode, case 0006 R-052).
internal static class SolutionUsesGatherer
{
    public static (IReadOnlyList<ProjectData> Projects, ImmutableArray<string> SourceNamespaces, IReadOnlyList<ProjectEdgeUse> CycleEdges) Gather(
        LoadedSolution loaded,
        RuleEngine engine,
        CancellationToken cancellationToken)
    {
        List<ProjectData> projects = [.. loaded.Projects.Select(static p => new ProjectData(p))];

        HashSet<string> sourceNamespaces = [with(StringComparer.Ordinal)];
        List<ProjectEdgeUse> cycleEdges = [];

        foreach (ProjectData data in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadedProject project = data.Project;
            Compilation compilation = project.Compilation;
            Project? roslynProject = loaded.Solution.GetProject(project.ProjectId);
            AnalyzerConfigOptionsProvider? provider = roslynProject?.AnalyzerOptions.AnalyzerConfigOptionsProvider;

            foreach (SyntaxTree tree in compilation.SyntaxTrees)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool isGenerated = GeneratedCodeDetector.IsGenerated(tree, provider, cancellationToken);
                bool includeForRule = !isGenerated && !project.IsTestProject;
                SemanticModel model = compilation.GetSemanticModel(tree);

                if (isGenerated && !project.IsTestProject)
                {
                    CollectGeneratedCandidates(tree, model, data, cancellationToken);
                }
                else
                {
                    CollectDeclaredNamespacesAndTypeIds(tree, model, data, includeForRule, sourceNamespaces, cancellationToken);
                }

                WalkUsesForTree(tree, model, data, project, includeForRule, engine, sourceNamespaces, cycleEdges, cancellationToken);
            }

            FinalizeOwnGenerated(data, sourceNamespaces);
        }

        return (projects, [.. sourceNamespaces], cycleEdges);
    }

    // Per-tree use walk: records the assembly of every used symbol
    // (test/generated included for SYA1001), then for non-test,
    // non-generated trees the symbol's source namespace into SYA1101's
    // union, runs `RuleEngine.Decide` with `reportDebtOnly: true` so
    // SYA1102/SYA1103 see debt-only hits, and records the cross-namespace
    // use as a cycle edge annotated with the project assembly. Logic
    // unchanged from the previous inline loop.
    private static void WalkUsesForTree(
        SyntaxTree tree,
        SemanticModel model,
        ProjectData data,
        LoadedProject project,
        bool includeForRule,
        RuleEngine engine,
        HashSet<string> sourceNamespaces,
        List<ProjectEdgeUse> cycleEdges,
        CancellationToken cancellationToken)
    {
        ImmutableArray<Use> uses = UseWalker.Walk(tree, model, cancellationToken);
        foreach (Use use in uses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? assemblyName = use.Symbol.ContainingAssembly?.Name;
            if (assemblyName is not null)
            {
                _ = data.UsedAssemblyNames.Add(assemblyName);
            }

            if (!includeForRule)
            {
                continue;
            }

            string sourceNs = use.SourceNamespace ?? string.Empty;
            _ = sourceNamespaces.Add(sourceNs);
            UseDecision decision = engine.Decide(sourceNs, use.Used, reportDebtOnly: true);

            if (string.Equals(sourceNs, use.Used.TargetNamespace, StringComparison.Ordinal))
            {
                continue;
            }

            EdgeUse edge = new(
                sourceNs,
                use.Used.TargetNamespace,
                use.Location.SourceTree?.FilePath ?? tree.FilePath,
                use.Location.SourceSpan.Start,
                use.Location);
            cycleEdges.Add(new ProjectEdgeUse(edge, project.AssemblyName, decision.IsDebtOnly));
        }
    }

    // One walk per tree yielding every namespace declaration symbol (regular
    // and file-scoped, with `Type` null) and every declared named type (with
    // its containing namespace and the type itself). Callers feed each yield
    // into the per-tree bookkeeping they own (source namespaces, source-name
    // type ids, or generated candidates). Cancellation checks live where the
    // original two loops had them.
    private static IEnumerable<(ISymbol Namespace, INamedTypeSymbol? Type)> DeclaredNamespaces(
        SyntaxTree tree,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        SyntaxNode root = tree.GetRoot(cancellationToken);
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case NamespaceDeclarationSyntax regular:
                    {
                        if (model.GetDeclaredSymbol(regular, cancellationToken) is { } declared)
                        {
                            yield return (declared, null);
                        }

                        break;
                    }
                case FileScopedNamespaceDeclarationSyntax scoped:
                    {
                        if (model.GetDeclaredSymbol(scoped, cancellationToken) is { } declaredScoped)
                        {
                            yield return (declaredScoped, null);
                        }

                        break;
                    }
            }
        }

        foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol named)
            {
                continue;
            }

            yield return (named.ContainingNamespace, named);
        }
    }

    // Collects declared namespaces (the namespace declaration symbols and the
    // containing namespace of every declared type, including the global
    // namespace as ""). For non-test, non-generated trees only: SYA1002's
    // namespace lists and SYA1101's union are about code, not tests or
    // generated output. Each declared namespace is added to the per-project
    // `ProjectData` (so SYA1002 sees it as a source for `AllowsNamespace`)
    // and to the solution-wide union for SYA1101 so a layer over a code-only
    // namespace does not get a false SYA1101. DeclaredTypeIds feeds SYA1002's
    // `AllowsNamespace` calls.
    private static void CollectDeclaredNamespacesAndTypeIds(
        SyntaxTree tree,
        SemanticModel model,
        ProjectData data,
        bool includeForRule,
        HashSet<string> sourceNamespaces,
        CancellationToken cancellationToken)
    {
        foreach ((ISymbol ns, INamedTypeSymbol? type) in DeclaredNamespaces(tree, model, cancellationToken))
        {
            AddNamespace(ns, data, includeForRule, sourceNamespaces);
            if (type is not null && includeForRule)
            {
                string? docId = type.GetDocumentationCommentId();
                if (!string.IsNullOrEmpty(docId))
                {
                    _ = data.DeclaredTypeIds.Add(docId);
                }
            }
        }
    }

    // Records every namespace declaration symbol and every declared type's
    // containing namespace (with the type's documentation comment id) from a
    // generated, non-test tree into `ProjectData.GeneratedCandidates`. The
    // final filter is `FinalizeOwnGenerated`'s job: counting every such
    // declaration in the candidate set, never roots an unqualified pair
    // (empty global namespace "", or `Microsoft.CodeAnalysis`,
    // `System.Runtime.CompilerServices`, `System.Text.RegularExpressions.Generated`,
    // etc. injected into almost every project by generators) at a project.
    // Uses `NamespaceDisplay` so the global namespace is recorded as "".
    private static void CollectGeneratedCandidates(
        SyntaxTree tree,
        SemanticModel model,
        ProjectData data,
        CancellationToken cancellationToken)
    {
        foreach ((ISymbol ns, INamedTypeSymbol? type) in DeclaredNamespaces(tree, model, cancellationToken))
        {
            AddGeneratedCandidate(ns, type?.GetDocumentationCommentId(), data);
        }
    }

    private static void AddGeneratedCandidate(ISymbol? symbol, string? typeId, ProjectData data)
    {
        if (symbol is null)
        {
            return;
        }

        string display = NamespaceDisplay(symbol);
        data.GeneratedCandidates.Add((display, typeId));
    }

    // Filters the raw candidate set collected from the project's non-test,
    // generated trees by the #633 rule: a candidate G counts when G is not ""
    // and (G == R or G starts with R + ".") for some R in
    // { data.Project.AssemblyName } ∪ { the project's non-generated declared
    // namespaces, excluding "" }. Survivors are added to
    // `OwnGeneratedNamespacesOrdered` (SYA1002 targets), the SYA1101 union
    // (so a layer or module pattern matching a generated-only namespace
    // does not get a wrong SYA1101), and `DeclaredTypeIds` (when the
    // surviving candidate carries a non-empty type id, so SYA1002's
    // set/target rules see the generated type). Ordinal comparisons only.
    private static void FinalizeOwnGenerated(ProjectData data, HashSet<string> sourceNamespaces)
    {
        HashSet<string> roots = [with(StringComparer.Ordinal)];
        if (!string.IsNullOrEmpty(data.Project.AssemblyName))
        {
            _ = roots.Add(data.Project.AssemblyName);
        }

        foreach (string ns in data.SourceNamespacesOrdered)
        {
            if (string.IsNullOrEmpty(ns))
            {
                continue;
            }

            _ = roots.Add(ns);
        }

        foreach ((string ns, string? typeId) in data.GeneratedCandidates)
        {
            if (string.IsNullOrEmpty(ns))
            {
                continue;
            }

            if (!GeneratedNamespaceMatchesRoot(ns, roots))
            {
                continue;
            }

            data.AddOwnGeneratedNamespace(ns);
            _ = sourceNamespaces.Add(ns);
            if (!string.IsNullOrEmpty(typeId))
            {
                _ = data.DeclaredTypeIds.Add(typeId);
            }
        }
    }

    private static bool GeneratedNamespaceMatchesRoot(string ns, HashSet<string> roots)
    {
        foreach (string r in roots)
        {
            if (string.Equals(ns, r, StringComparison.Ordinal))
            {
                return true;
            }

            if (ns.StartsWith(r + ".", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddNamespace(ISymbol? symbol, ProjectData data, bool includeForRule, HashSet<string> sourceNamespaces)
    {
        if (symbol is null || !includeForRule)
        {
            return;
        }

        string display = NamespaceDisplay(symbol);
        data.AddSourceNamespace(display);
        _ = sourceNamespaces.Add(display);
    }

    private static string NamespaceDisplay(ISymbol symbol)
    {
        if (symbol is INamespaceSymbol ns)
        {
            return ns.IsGlobalNamespace ? string.Empty : ns.ToDisplayString();
        }

        return symbol.ToDisplayString();
    }
}
