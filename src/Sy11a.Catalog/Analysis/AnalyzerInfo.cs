using Microsoft.CodeAnalysis;

namespace Sy11a.Catalog.Analysis;

internal sealed record AnalyzerInfo(
    IReadOnlyList<DiagnosticDescriptor> Descriptors,
    bool SupportsCSharp,
    string TypeName);