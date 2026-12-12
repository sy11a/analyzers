using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Sy11a.Analyzers.Suppressors;

/// <summary>
/// Suppresses MA0182 on internal types a framework activates by reflection: MVC
/// controllers, MediatR handlers and EF Core design-time factories. CA1515 forbids
/// the <c>public</c> alternative in an executable, so no source form satisfies both
/// rules. The match is on the type relation only, never on a
/// name or a path.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ReflectionActivatedTypeSuppressor : PolicySuppressor<TypeDeclarationSyntax>
{
    private static readonly SuppressionDescriptor _rule = new(
        id: "SYS0002",
        suppressedDiagnosticId: "MA0182",
        justification: "MVC, MediatR and EF Core design-time tools activate these types by reflection, and CA1515 forbids public in an executable; see Sy11a.Analyzers decision 0005");

    /// <summary>
    /// Creates the SYS0002 suppressor.
    /// </summary>
    public ReflectionActivatedTypeSuppressor()
        : base(_rule)
    {
    }

    private protected override Func<SuppressionCandidate<TypeDeclarationSyntax>, bool>? CreateFilter(SuppressionAnalysisContext context)
    {
        Compilation compilation = context.Compilation;
        INamedTypeSymbol? controllerBase = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase");
        INamedTypeSymbol?[] handlerInterfaces =
        [
            compilation.GetTypeByMetadataName("MediatR.IRequestHandler`2"),
            compilation.GetTypeByMetadataName("MediatR.IRequestHandler`1"),
            compilation.GetTypeByMetadataName("MediatR.INotificationHandler`1"),
            compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory`1"),
        ];
        if (controllerBase is null && Array.TrueForAll(handlerInterfaces, type => type is null))
        {
            return null;
        }

        return candidate => SuppressorDiagnostics.DeclaredClass(candidate, context.CancellationToken) is { } symbol
            && (SuppressorDiagnostics.DerivesFrom(symbol, controllerBase) || ImplementsAny(symbol, handlerInterfaces));
    }

    private static bool ImplementsAny(INamedTypeSymbol symbol, INamedTypeSymbol?[] interfaces)
    {
        foreach (INamedTypeSymbol iface in symbol.AllInterfaces)
        {
            if (SuppressorDiagnostics.IsAnyOf(iface.OriginalDefinition, interfaces))
            {
                return true;
            }
        }

        return false;
    }
}
