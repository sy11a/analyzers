using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Analyzers.Architecture;

// The shared shape-layer matching routine (case 0005 step 4 D2/D3):
// every analyzer or tool that asks "does this layer carry shapes" or
// "which of the manifest's shaped layers match this namespace" goes
// through here, so a syntax change to `ManifestLayer.Namespaces` or
// `NamespacePattern.Matches` touches one method instead of two.
// `AnyLayerHasShapes` is a fast gate the analyzers'
// compilation-start action runs; the typed helper returns the shaped
// layers whose `Namespaces` match a namespace string (`""` is the
// global namespace), in manifest order.
public static class ShapeLayers
{
    public static bool AnyLayerHasShapes(ArchitectureManifest manifest)
    {
        if (manifest is null)
        {
            throw new ArgumentNullException(nameof(manifest));
        }

        foreach (ManifestLayer layer in manifest.Layers)
        {
            if (!layer.Shapes.IsDefaultOrEmpty)
            {
                return true;
            }
        }

        return false;
    }

    public static IEnumerable<ManifestLayer> MatchingLayers(ArchitectureManifest manifest, string @namespace)
    {
        if (manifest is null)
        {
            throw new ArgumentNullException(nameof(manifest));
        }

        return MatchingLayersCore(manifest, @namespace);
    }

    private static IEnumerable<ManifestLayer> MatchingLayersCore(ArchitectureManifest manifest, string @namespace)
    {
        foreach (ManifestLayer layer in manifest.Layers)
        {
            if (layer.Shapes.IsDefaultOrEmpty)
            {
                continue;
            }

            if (AnyMatches(layer.Namespaces, @namespace))
            {
                yield return layer;
            }
        }
    }

    private static bool AnyMatches(ImmutableArray<NamespacePattern> patterns, string ns)
    {
        foreach (NamespacePattern pattern in patterns)
        {
            if (pattern.Matches(ns))
            {
                return true;
            }
        }

        return false;
    }
}
