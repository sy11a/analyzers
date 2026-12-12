namespace Sy11a.Catalog.Analysis;

internal sealed record CodeFixInfo(
    IReadOnlyList<string> FixableDiagnosticIds,
    bool FixAllProvider,
    string TypeName);