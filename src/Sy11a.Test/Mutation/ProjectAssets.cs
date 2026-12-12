using System.Text.Json;

namespace Sy11a.Test.Mutation;

// Pure `obj/project.assets.json` parser for the survivor ranking's
// per-production-project reference list (R-091). Returns each
// compile asset's package-relative path with the list of package
// folders; the Cli side picks the folder the asset actually lives in.
internal static class ProjectAssets
{
    private const string PlaceholderSentinel = "_._";

    private const string BinPlaceholderDirectory = "bin/placeholder/";

    private const string PackageType = "package";

    public static IReadOnlyList<CompileAsset> Compile(string? projectAssetsJson, string? targetFramework)
    {
        if (string.IsNullOrWhiteSpace(projectAssetsJson))
        {
            return [];
        }

        using JsonDocument document = ParseOrDefault(projectAssetsJson);
        JsonElement root = document.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
        {
            return [];
        }

        if (!TryGetObject(root, "targets", out JsonElement targets)
            || !TryGetObject(root, "libraries", out JsonElement libraries))
        {
            return [];
        }

        if (!TryResolvePerFramework(targets, targetFramework, out JsonElement perFramework))
        {
            return [];
        }

        IReadOnlyList<string> packageFolders = ReadPackageFolders(root);
        return CollectAssets(perFramework, libraries, packageFolders);
    }

    private static JsonDocument ParseOrDefault(string projectAssetsJson)
    {
        try
        {
            return JsonDocument.Parse(projectAssetsJson);
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}");
        }
    }

    private static bool TryGetObject(JsonElement parent, string key, out JsonElement value)
    {
        if (parent.TryGetProperty(key, out value) && value.ValueKind is JsonValueKind.Object)
        {
            return true;
        }

        value = default;
        return false;
    }

    // A multi-targeted project is ranked against its first target
    // framework: the named TFM, otherwise the first `targets` key in file order.
    private static bool TryResolvePerFramework(JsonElement targets, string? targetFramework, out JsonElement perFramework)
    {
        perFramework = default;
        if (targets.ValueKind is not JsonValueKind.Object)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(targetFramework))
        {
            return targets.TryGetProperty(targetFramework, out perFramework)
                && perFramework.ValueKind is JsonValueKind.Object;
        }

        foreach (JsonProperty entry in targets.EnumerateObject())
        {
            if (entry.Value.ValueKind is JsonValueKind.Object)
            {
                perFramework = entry.Value;
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> ReadPackageFolders(JsonElement root)
    {
        if (!TryGetObject(root, "packageFolders", out JsonElement folders))
        {
            return [];
        }

        List<string> list = [];
        foreach (JsonProperty folder in folders.EnumerateObject())
        {
            string key = folder.Name;
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            list.Add(key.EndsWith('/', StringComparison.Ordinal) ? key : key + "/");
        }

        return list;
    }

    // Only `package` library entries yield real files. `_._` is the
    // NuGet "no asset for this TFM" sentinel; `bin/placeholder/` is the
    // project-to-project reference sentinel NuGet writes into the assets.
    private static IReadOnlyList<CompileAsset> CollectAssets(
        JsonElement perFramework,
        JsonElement libraries,
        IReadOnlyList<string> packageFolders)
    {
        List<CompileAsset> assets = [];
        foreach (JsonProperty entry in perFramework.EnumerateObject())
        {
            AppendNonPlaceholderAssets(libraries, entry, packageFolders, assets);
        }

        return assets;
    }

    private static void AppendNonPlaceholderAssets(
        JsonElement libraries,
        JsonProperty entry,
        IReadOnlyList<string> packageFolders,
        List<CompileAsset> assets)
    {
        if (entry.Value.ValueKind is not JsonValueKind.Object)
        {
            return;
        }

        if (!IsPackageEntry(entry.Value) || !IsPackageLibrary(libraries, entry.Name, out string? packagePath))
        {
            return;
        }

        string rooted = packagePath!.EndsWith('/', StringComparison.Ordinal) ? packagePath : packagePath + "/";
        if (!TryGetObject(entry.Value, "compile", out JsonElement compile))
        {
            return;
        }

        foreach (JsonProperty asset in compile.EnumerateObject())
        {
            if (!IsPlaceholderAsset(asset.Name))
            {
                assets.Add(new CompileAsset(rooted + asset.Name, packageFolders));
            }
        }
    }

    private static bool IsPackageEntry(JsonElement value)
    {
        if (!value.TryGetProperty("type", out JsonElement type) || type.ValueKind is not JsonValueKind.String)
        {
            return false;
        }

        return string.Equals(type.GetString(), PackageType, StringComparison.Ordinal);
    }

    private static bool IsPackageLibrary(JsonElement libraries, string key, out string? path)
    {
        path = null;
        if (!libraries.TryGetProperty(key, out JsonElement library) || library.ValueKind is not JsonValueKind.Object)
        {
            return false;
        }

        if (!library.TryGetProperty("type", out JsonElement libraryType)
            || libraryType.ValueKind is not JsonValueKind.String
            || !string.Equals(libraryType.GetString(), PackageType, StringComparison.Ordinal))
        {
            return false;
        }

        if (!library.TryGetProperty("path", out JsonElement packagePathElement)
            || packagePathElement.ValueKind is not JsonValueKind.String)
        {
            return false;
        }

        path = packagePathElement.GetString();
        return !string.IsNullOrEmpty(path);
    }

    private static bool IsPlaceholderAsset(string relativeAssetPath)
    {
        if (relativeAssetPath is PlaceholderSentinel)
        {
            return true;
        }

        if (relativeAssetPath.EndsWith("/" + PlaceholderSentinel, StringComparison.Ordinal))
        {
            return true;
        }

        return relativeAssetPath.StartsWith(BinPlaceholderDirectory, StringComparison.Ordinal);
    }
}
