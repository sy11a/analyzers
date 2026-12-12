using System.Reflection;

namespace Sy11a.Arch.Cli;

// The Sy11a.Analyzers version sy11a-arch was built against, read from the
// `[assembly: AssemblyMetadata("Sy11aPackageVersion", ...)]` attribute the
// project's MSBuild target writes (see Sy11a.Arch.csproj, mirroring the
// Sy11a.Lint.csproj pattern). SY-POLICYVERSION compares every loaded
// project's `Sy11aAnalyzersVersion` to this value; an empty value here means
// the tool itself was built without a Version element to read, which the
// check turns into a tool problem of its own.
internal static class EmbeddedPackageVersion
{
    public static string PackageVersion { get; } = ReadEmbedded("Sy11aPackageVersion");

    private static string ReadEmbedded(string key)
    {
        Assembly assembly = typeof(EmbeddedPackageVersion).Assembly;
        foreach (AssemblyMetadataAttribute attribute in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (string.Equals(attribute.Key, key, StringComparison.Ordinal))
            {
                return attribute.Value ?? string.Empty;
            }
        }

        return string.Empty;
    }
}