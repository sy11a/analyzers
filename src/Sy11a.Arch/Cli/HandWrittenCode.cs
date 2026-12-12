using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// Hand-written vs generator-source gate (case 0003 R-050). Rejects symbols
// that live only in source-generator output: a `partial` method declared
// by hand and implemented by a generator still has a non-generated
// location, so it survives. A null source tree counts as hand-written.
internal static class HandWrittenCode
{
    public static bool HasLocation(ISymbol symbol, AnalyzerConfigOptionsProvider? provider, CancellationToken cancellationToken)
    {
        foreach (Location location in symbol.Locations)
        {
            if (!location.IsInSource)
            {
                continue;
            }

            SyntaxTree? tree = location.SourceTree;
            if (tree is null)
            {
                return true;
            }

            if (!GeneratedCodeDetector.IsGenerated(tree, provider, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    public static AnalyzerConfigOptionsProvider? GetProvider(LoadedSolution loaded, LoadedProject project)
        => loaded.Solution.GetProject(project.ProjectId)?.AnalyzerOptions.AnalyzerConfigOptionsProvider;
}
