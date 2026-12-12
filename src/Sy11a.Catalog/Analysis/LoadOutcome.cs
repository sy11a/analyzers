namespace Sy11a.Catalog.Analysis;

internal sealed record LoadOutcome(
    string AssemblyPath,
    IReadOnlyList<AnalyzerInfo> Analyzers,
    IReadOnlyList<CodeFixInfo> CodeFixes,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> SkippedTypeNames);