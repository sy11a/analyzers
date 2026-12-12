using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.SmallTests;

/// <summary>
/// One compilation for a suppressor's shared pipeline cases: a stand-in analyzer factory (the reported id in, the
/// analyzer out), the compilation, and the span texts of a finding the suppressor must suppress and of a finding of the
/// same id it must keep.
/// </summary>
internal sealed record SuppressorCase(
    DiagnosticSuppressor Suppressor,
    Func<string, DiagnosticAnalyzer> StandIn,
    Compilation Compilation,
    string InScope,
    string OutOfScope);
