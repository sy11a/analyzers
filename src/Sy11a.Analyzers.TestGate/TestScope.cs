using System;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.TestGate;

// The test scope the test-gate analyzers share: a compilation of a test project,
// by the build properties the package's targets hand over.
internal static class TestScope
{
    public static bool IsTestScope(AnalyzerConfigOptions globalOptions)
    {
        return IsFlagOn(globalOptions, "build_property.IsTestProject")
            || IsFlagOn(globalOptions, "build_property.IsTestingPlatformApplication")
            || (globalOptions.TryGetValue("build_property.Sy11aTestTier", out string? tier) && tier.Trim().Length is not 0);
    }

    // The compilation-start action every test-gate analyzer registers: it runs
    // only in the test scope. The analyzer's own Initialize still configures
    // generated-code analysis and concurrent execution itself (RS1025/RS1026
    // read those calls in Initialize).
    public static void RegisterCompilationStartAction(AnalysisContext context, Action<CompilationStartAnalysisContext> startAction)
    {
        context.RegisterCompilationStartAction(startContext =>
        {
            if (!IsTestScope(startContext.Options.AnalyzerConfigOptionsProvider.GlobalOptions))
            {
                return;
            }

            startAction(startContext);
        });
    }

    private static bool IsFlagOn(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out string? value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
