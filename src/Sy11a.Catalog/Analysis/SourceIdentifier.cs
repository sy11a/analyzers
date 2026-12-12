using System.Security;
using System.Xml;
using System.Xml.Linq;
using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.Analysis;

internal static class SourceIdentifier
{
    public static bool IsSourceIdentificationFailure(Exception ex)
    {
        return ex is InvalidOperationException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or SecurityException or XmlException;
    }

    public static Source Identify(string fullPath, string sdkVersion) =>
        Identify(fullPath, sdkVersion, sy11aAnalyzersSource: null);

    public static Source Identify(string fullPath, string sdkVersion, Source? sy11aAnalyzersSource)
    {
        string normalized = fullPath.Replace('\\', '/');

        if (IsSdkNetAnalyzersPath(normalized))
        {
            return new Source("SDK NetAnalyzers", sdkVersion);
        }
        if (IsSdkCodeStylePath(normalized))
        {
            return new Source("SDK CodeStyle", sdkVersion);
        }
        if (TryExtractNuGetPath(normalized, out string? packageDirectory, out string? version))
        {
            string packageId = ReadPackageId(Path.Combine(packageDirectory!, version!));
            return new Source(packageId, version!);
        }
        if (IsSy11aAnalyzersAnalyzerPath(normalized))
        {
            return sy11aAnalyzersSource ?? throw UnableToIdentify(fullPath);
        }

        throw UnableToIdentify(fullPath);
    }

    private static InvalidOperationException UnableToIdentify(string fullPath)
    {
        return new InvalidOperationException(
            $"Unable to identify the package owning analyzer DLL '{fullPath}'."
            + " Expected either an SDK path under /usr/lib64/dotnet/sdk/.../Sdks/Microsoft.NET.Sdk/(analyzers|codestyle)/cs/ or a NuGet cache path under ~/.nuget/packages/<id>/<version>/.");
    }

    private static bool IsSdkNetAnalyzersPath(string normalized)
        => Contains(normalized, "/Sdks/Microsoft.NET.Sdk/analyzers/");

    private static bool IsSdkCodeStylePath(string normalized)
        => Contains(normalized, "/Sdks/Microsoft.NET.Sdk/codestyle/");

    // The package's own analyzer DLLs, built in-tree and loaded by the probe project:
    // the SYT test-gate analyzer (case 0002), the SYG0001 policy analyzer (case
    // 0001) and the SYA architecture analyzer (case 0003). All belong to the
    // Sy11a.Analyzers source recorded from the packaging project's <Version>.
    private static bool IsSy11aAnalyzersAnalyzerPath(string normalized)
    {
        return IsSy11aAnalyzersPackagePath(normalized, "Sy11a.Analyzers.TestGate")
            || IsSy11aAnalyzersPackagePath(normalized, "Sy11a.Analyzers.Policy")
            || IsSy11aAnalyzersPackagePath(normalized, "Sy11a.Analyzers.Architecture");
    }

    // The path of one of the package's own analyzer assemblies: the assembly's own
    // folder and the file name of its DLL, both spelled with the assembly name.
    private static bool IsSy11aAnalyzersPackagePath(string normalized, string assemblyName)
    {
        return Contains(normalized, $"/{assemblyName}/")
            && normalized.EndsWith($"/{assemblyName}.dll", StringComparison.Ordinal);
    }

    private static bool TryExtractNuGetPath(string normalized, out string? packageDirectory, out string? version)
    {
        packageDirectory = null;
        version = null;

        const string marker = "/.nuget/packages/";
        int markerIndex = normalized.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return false;
        }

        string after = normalized[(markerIndex + marker.Length)..];
        int firstSlash = after.IndexOf('/', StringComparison.Ordinal);
        if (firstSlash < 0)
        {
            return false;
        }

        packageDirectory = normalized[..(markerIndex + marker.Length + firstSlash)];
        string rest = after[(firstSlash + 1)..];
        int secondSlash = rest.IndexOf('/', StringComparison.Ordinal);
        if (secondSlash < 0)
        {
            return false;
        }

        version = rest[..secondSlash];
        return true;
    }

    private static string ReadPackageId(string packageVersionDirectory)
    {
        string nuspec = Directory.EnumerateFiles(packageVersionDirectory, "*.nuspec").FirstOrDefault() ?? throw new InvalidOperationException(
                $"No .nuspec found in '{packageVersionDirectory}'.");
        try
        {
            XDocument doc = XDocument.Load(nuspec);
            string? id = doc.Descendants()
                .Where(e => e.Name.LocalName is "id")
                .Select(e => e.Value.Trim())
                .FirstOrDefault();
            if (string.IsNullOrEmpty(id))
            {
                throw new InvalidOperationException(
                    $"No <id> element in '{nuspec}'.");
            }
            return id;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Failed to read package id from '{nuspec}': {ex.Message}", ex);
        }
    }

    private static bool Contains(string haystack, string needle)
        => haystack.Contains(needle, StringComparison.Ordinal);
}