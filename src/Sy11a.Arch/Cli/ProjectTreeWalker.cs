using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// The "non-generated tree of a project" walk shared by `UseBasedMetrics`,
// `UseCollector` and `StructuralCandidates`. Resolves the compilation, fetches the
// analyzer-config provider, honours cancellation, skips generated trees, and emits
// one `(tree, model) -> ...` callback per non-generated tree so the per-tree work
// stays in the caller.
internal static class ProjectTreeWalker
{
    public static void ForEachNonGeneratedTree(
        LoadedProject project,
        LoadedSolution loaded,
        Action<SyntaxTree, SemanticModel> action,
        CancellationToken cancellationToken)
    {
        Compilation compilation = project.Compilation;
        Project? roslynProject = loaded.Solution.GetProject(project.ProjectId);
        AnalyzerConfigOptionsProvider? provider = roslynProject?.AnalyzerOptions.AnalyzerConfigOptionsProvider;

        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GeneratedCodeDetector.IsGenerated(tree, provider, cancellationToken))
            {
                continue;
            }

            action(tree, compilation.GetSemanticModel(tree));
        }
    }
}
