using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sy11a.Analyzers.Architecture;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Pack;

// The unmarked list of `pack --diff`'s Advisory section (case 0005
// step 4 D3, R-031): every PUBLIC named type (class, struct, record;
// not interface, enum, delegate, static class; a nested type only when
// every container is also public) declared in a touched document whose
// namespace matches a layer with `shapes:` and that `ShapeMarkers.IsMarked`
// does not flag. The list is report-only; it does not change exit codes
// or the diff header.
//
// The matching logic reuses `ShapeLayers.MatchingLayers` (the public
// static helper the analyzer itself reads), so a layer's namespace
// pattern affects both through one implementation. The marker test
// reuses `ShapeMarkers`.
//
// The list is empty when no layer has shapes. Items are sorted by name
// ordinally so two runs on the same tree give the same order (R-003).
internal static class UnmarkedShapeBuilder
{
    public static async Task<IReadOnlyList<PackItem>> ComputeAsync(
        TouchedSet touched,
        LoadedSolution loaded,
        ArchitectureManifest manifest,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(touched);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        if (!ShapeLayers.AnyLayerHasShapes(manifest))
        {
            return [];
        }

        Dictionary<string, List<Document>> documentsByAbsolutePath = TouchedSetBuilder.BuildDocumentIndex(
            loaded.Solution, cancellationToken);

        List<PackItem> items = [];
        HashSet<string> seenNames = [with(StringComparer.Ordinal)];
        foreach (TouchedFile file in touched.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = TouchedSetBuilder.IndexKey(file.RepoRelativePath, repositoryRoot);
            if (!documentsByAbsolutePath.TryGetValue(key, out List<Document>? documents))
            {
                continue;
            }

            foreach (Document document in documents)
            {
                IReadOnlyList<PackItem> fileItems = await CollectFileAsync(document, manifest, cancellationToken).ConfigureAwait(false);
                foreach (PackItem item in fileItems)
                {
                    if (seenNames.Add(item.Name))
                    {
                        items.Add(item);
                    }
                }
            }
        }

        PackItems.SortByName(items);
        return items;
    }

    private static async Task<IReadOnlyList<PackItem>> CollectFileAsync(
        Document document,
        ArchitectureManifest manifest,
        CancellationToken cancellationToken)
    {
        SyntaxTree? tree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
        if (tree is null)
        {
            return [];
        }

        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return [];
        }

        SyntaxNode root = await tree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        List<PackItem> items = [];
        foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol named)
            {
                continue;
            }

            if (!IsCandidatePublicType(named))
            {
                continue;
            }

            string namespaceDisplay = named.ContainingNamespace is { IsGlobalNamespace: false } containing
                ? containing.ToDisplayString()
                : string.Empty;
            List<string> layers = [];
            foreach (ManifestLayer layer in ShapeLayers.MatchingLayers(manifest, namespaceDisplay))
            {
                layers.Add(layer.Name);
            }

            if (layers.Count is 0)
            {
                continue;
            }

            if (ShapeMarkers.IsMarked(named))
            {
                continue;
            }

            string? id = named.GetDocumentationCommentId();
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            layers.Sort(StringComparer.Ordinal);
            items.Add(BuildItem(id, layers, named));
        }

        return items;
    }

    private static PackItem BuildItem(string id, IReadOnlyList<string> layers, INamedTypeSymbol type)
    {
        string layerList = string.Join(", ", layers);
        string display = type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
        string text = "- unmarked in shaped layer " + layerList + ": " + display;
        string name = "shape/unmarked/" + id;
        return new PackItem(name, text);
    }

    // True when the type is a candidate for the unmarked list: public,
    // a class, struct or record (not an interface, enum or delegate),
    // not static, and a nested type only when every containing type is
    // public.
    private static bool IsCandidatePublicType(INamedTypeSymbol type)
    {
        if (type.DeclaredAccessibility is not Accessibility.Public)
        {
            return false;
        }

        if (type.TypeKind is TypeKind.Interface or TypeKind.Enum or TypeKind.Delegate)
        {
            return false;
        }

        if (type.IsStatic)
        {
            return false;
        }

        for (INamedTypeSymbol? containing = type.ContainingType; containing is not null; containing = containing.ContainingType)
        {
            if (containing.DeclaredAccessibility is not Accessibility.Public)
            {
                return false;
            }
        }

        return true;
    }
}
