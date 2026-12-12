using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Architecture;

// One source of truth for "this compilation is a test project".
// The SYA00xx dependency rules do not run in test projects
// (case 0003 R-021), and SYA02xx shape rules follow the same
// rule (case 0005 step 4 D2). Both `DependencyAnalyzer` and
// `ShapeAnalyzer` gate their compilation-start action on it, so
// the check lives here once.
internal static class TestProjectDetector
{
    private const string IsTestProjectOption = "build_property.IsTestProject";

    private const string IsTestingPlatformApplicationOption = "build_property.IsTestingPlatformApplication";

    public static bool IsTestProject(Compilation compilation, AnalyzerOptions options)
    {
        AnalyzerConfigOptionsProvider provider = options.AnalyzerConfigOptionsProvider;
        if (IsTest(provider.GlobalOptions))
        {
            return true;
        }

        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            if (IsTest(provider.GetOptions(tree)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTest(AnalyzerConfigOptions treeOptions)
    {
        return (treeOptions.TryGetValue(IsTestProjectOption, out string? value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            || (treeOptions.TryGetValue(IsTestingPlatformApplicationOption, out value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
    }
}