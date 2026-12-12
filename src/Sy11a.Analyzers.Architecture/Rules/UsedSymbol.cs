using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Architecture.Rules;

public sealed class UsedSymbol
{
    public UsedSymbol(string targetNamespace, string documentationId, ImmutableArray<string> containingTypeIds)
    {
        TargetNamespace = targetNamespace ?? string.Empty;
        DocumentationId = documentationId ?? string.Empty;
        ContainingTypeIds = containingTypeIds.IsDefault ? [] : containingTypeIds;
    }

    public string TargetNamespace { get; }

    public string DocumentationId { get; }

    public ImmutableArray<string> ContainingTypeIds { get; }

    public static UsedSymbol From(ISymbol symbol)
    {
        ISymbol definition = symbol switch
        {
            IMethodSymbol { MethodKind: MethodKind.ReducedExtension, ReducedFrom: IMethodSymbol reduced } => reduced.OriginalDefinition,
            IMethodSymbol method => method.OriginalDefinition,
            IPropertySymbol property => property.OriginalDefinition,
            IEventSymbol @event => @event.OriginalDefinition,
            IFieldSymbol field => field.OriginalDefinition,
            INamedTypeSymbol type => type.OriginalDefinition,
            _ => symbol,
        };

        return new UsedSymbol(
            TargetNamespaceOf(definition),
            definition.GetDocumentationCommentId() ?? string.Empty,
            ContainingTypeIdsOf(definition));
    }

    private static string TargetNamespaceOf(ISymbol definition)
    {
        INamedTypeSymbol? type = definition as INamedTypeSymbol ?? definition.ContainingType;
        while (type?.ContainingType is not null)
        {
            type = type.ContainingType;
        }

        if (type is null)
        {
            return string.Empty;
        }

        if (type.ContainingNamespace is { IsGlobalNamespace: false } ns)
        {
            return ns.ToDisplayString();
        }

        return string.Empty;
    }

    private static ImmutableArray<string> ContainingTypeIdsOf(ISymbol definition)
    {
        ImmutableArray<string>.Builder builder = ImmutableArray.CreateBuilder<string>();
        for (INamedTypeSymbol? type = definition as INamedTypeSymbol ?? definition.ContainingType;
             type is not null;
             type = type.ContainingType)
        {
            builder.Add(type.OriginalDefinition.GetDocumentationCommentId() ?? string.Empty);
        }

        return builder.ToImmutable();
    }
}
