using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sy11a.Analyzers.Suppressors;

internal static class SuppressorDiagnostics
{
    // #904: the class a type declaration declares. The typed C# overload of
    // GetDeclaredSymbol is used on purpose: with a generic declaration type,
    // RS1039 reports that the call will always return null.
    internal static INamedTypeSymbol? DeclaredClass(
        SuppressionCandidate<TypeDeclarationSyntax> candidate,
        CancellationToken cancellationToken)
    {
        return candidate.Model.GetDeclaredSymbol(candidate.Node, cancellationToken)
            is { TypeKind: TypeKind.Class } symbol ? symbol : null;
    }

    // A metadata type of another assembly: a same-named type of the analyzed
    // compilation, or a type declared in source, never matches.
    internal static INamedTypeSymbol? ForeignType(Compilation compilation, string metadataName)
    {
        INamedTypeSymbol? type = compilation.GetTypeByMetadataName(metadataName);
        if (type is null
            || SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly))
        {
            return null;
        }

        foreach (Location location in type.Locations)
        {
            if (!location.IsInMetadata)
            {
                return null;
            }
        }

        return type;
    }

    internal static bool IsAnyOf(INamedTypeSymbol type, INamedTypeSymbol?[] candidates)
    {
        foreach (INamedTypeSymbol? candidate in candidates)
        {
            if (SymbolEqualityComparer.Default.Equals(type, candidate))
            {
                return true;
            }
        }

        return false;
    }

    // The class derives, at any depth, from the base type; a missing base
    // type (null) never matches.
    internal static bool DerivesFrom(INamedTypeSymbol symbol, INamedTypeSymbol? baseType)
    {
        if (baseType is null)
        {
            return false;
        }

        for (INamedTypeSymbol? current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasAttribute(ISymbol symbol, INamedTypeSymbol? attribute)
    {
        if (attribute is null)
        {
            return false;
        }

        foreach (AttributeData data in symbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute))
            {
                return true;
            }
        }

        return false;
    }
}
