using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Suppressors;

/// <summary>
/// Suppresses MA0053 and CA1852 ("seal the class") on a class whose base-type
/// chain contains <c>System.Reflection.DispatchProxy</c>. The runtime proxy
/// generator derives a type from that class and throws for a sealed base
/// (<c>BaseType_Cannot_Be_Sealed</c>), so no source form satisfies both rules. The match is
/// on the type relation only: DispatchProxy is the metadata type of another
/// assembly, compared by symbol, never by a name or a path; a type of the same
/// name declared in the compilation does not count.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DispatchProxyBaseSuppressor : PolicySuppressor<TypeDeclarationSyntax>
{
    private const string Justification = "System.Reflection.DispatchProxy derives the proxy type from this class at run time and refuses a sealed base, so it cannot be sealed; see Sy11a.Analyzers decision 0005";

    private static readonly SuppressionDescriptor _makeClassSealed = new(
        id: "SYS0006",
        suppressedDiagnosticId: "MA0053",
        justification: Justification);

    private static readonly SuppressionDescriptor _sealInternalTypes = new(
        id: "SYS0006",
        suppressedDiagnosticId: "CA1852",
        justification: Justification);

    /// <summary>
    /// Creates the SYS0006 suppressor.
    /// </summary>
    public DispatchProxyBaseSuppressor()
        : base(_makeClassSealed, _sealInternalTypes)
    {
    }

    private protected override Func<SuppressionCandidate<TypeDeclarationSyntax>, bool>? CreateFilter(SuppressionAnalysisContext context)
    {
        INamedTypeSymbol? dispatchProxy = SuppressorDiagnostics.ForeignType(context.Compilation, "System.Reflection.DispatchProxy");
        if (dispatchProxy is null)
        {
            return null;
        }

        return candidate => SuppressorDiagnostics.DeclaredClass(candidate, context.CancellationToken) is { } symbol
            && SuppressorDiagnostics.DerivesFrom(symbol, dispatchProxy);
    }
}
