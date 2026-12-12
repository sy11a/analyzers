using System.Reflection;
using System.Runtime.Loader;

namespace Sy11a.Catalog.Analysis;

internal sealed class AnalyzerLoadContext : AssemblyLoadContext
{
    private readonly string _assemblyDirectory;

    public AnalyzerLoadContext(string assemblyPath)
        : base(isCollectible: false)
    {
        _assemblyDirectory = Path.GetDirectoryName(assemblyPath) ?? string.Empty;
        Resolving += (_, assemblyName) => OnResolving(assemblyName);
    }

    private Assembly? OnResolving(AssemblyName assemblyName)
    {
        string simple = assemblyName.Name ?? string.Empty;
        if (simple.Length is 0)
        {
            return null;
        }

        if (simple.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal))
        {
            Assembly? hostMatch = Default.Assemblies
                .FirstOrDefault(a => string.Equals(a.GetName().Name, simple, StringComparison.Ordinal));
            if (hostMatch is not null)
            {
                return hostMatch;
            }
        }

        string directoryPath = Path.Combine(_assemblyDirectory, simple + ".dll");
        if (File.Exists(directoryPath))
        {
            return LoadFromAssemblyPath(directoryPath);
        }

        string? nugetCachePath = FindInNuGetCache(simple, assemblyName.Version);
        if (nugetCachePath is not null)
        {
            return LoadFromAssemblyPath(nugetCachePath);
        }

        Assembly? fallback = Default.Assemblies
            .FirstOrDefault(a => string.Equals(a.GetName().Name, simple, StringComparison.Ordinal));
        return fallback;
    }

    private static string? FindInNuGetCache(string assemblyName, Version? requiredVersion)
    {
        string nugetRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".nuget",
            "packages");
        if (!Directory.Exists(nugetRoot))
        {
            return null;
        }

        string directoryName = assemblyName.ToLowerInvariant();
        string packageRoot = Path.Combine(nugetRoot, directoryName);
        if (!Directory.Exists(packageRoot))
        {
            return null;
        }

        string? bestCandidate = null;
        foreach (string versionDir in Directory.EnumerateDirectories(packageRoot))
        {
            string versionName = Path.GetFileName(versionDir);
            if (requiredVersion is not null && !VersionMatches(versionName, requiredVersion))
            {
                continue;
            }

            string libDir = Path.Combine(versionDir, "lib");
            if (!Directory.Exists(libDir))
            {
                continue;
            }

            foreach (string tfmDir in Directory.EnumerateDirectories(libDir))
            {
                string candidate = Path.Combine(tfmDir, assemblyName + ".dll");
                if (File.Exists(candidate))
                {
                    if (requiredVersion is not null)
                    {
                        return candidate;
                    }

                    bestCandidate ??= candidate;
                }
            }
        }
        return bestCandidate;
    }

    private static bool VersionMatches(string versionString, Version required)
    {
        if (!Version.TryParse(versionString, out Version? parsed))
        {
            return false;
        }

        return parsed.Major == required.Major
            && parsed.Minor == required.Minor;
    }
}