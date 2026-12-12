using System.Reflection;

namespace Sy11a.Lint.Report;

// Metadata about the package the lint was built against. Read from assembly attributes
// (see src/Sy11a.Lint/Sy11a.Lint.csproj): the audit SDK is the SDK the package was
// audited against (used by SY-SDK), and PackageVersion and the embedded hashes identify
// which on-disk globalconfig files count as the package's own at that exact version.
internal static class AuditedSdk
{
    public static string Version { get; } = ReadEmbedded("Sy11aAuditedSdkVersion");

    public static string PackageVersion { get; } = ReadEmbedded("Sy11aPackageVersion");

    // Hash of src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.globalconfig at the
    // current build of the lint. Recorded so a consumer can decide that an on-disk file is
    // the package's own at this version only when its content matches.
    public static string MainConfigHash { get; } = ReadEmbedded("Sy11aMainConfigHash");

    // Hash of src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.TestProjects.globalconfig.
    public static string TestProjectsConfigHash { get; } = ReadEmbedded("Sy11aTestProjectsConfigHash");

    // Hash of src/Sy11a.Analyzers/buildTransitive/BannedSymbols.Sy11a.TierMedium.txt,
    // the banned-symbol list the package's targets add for the small and medium tiers.
    public static string TierMediumListHash { get; } = ReadEmbedded("Sy11aTierMediumListHash");

    // Hash of src/Sy11a.Analyzers/buildTransitive/BannedSymbols.Sy11a.TierSmall.txt,
    // the list added on top for the small tier.
    public static string TierSmallListHash { get; } = ReadEmbedded("Sy11aTierSmallListHash");

    // Hash of src/Sy11a.Analyzers/buildTransitive/BannedSymbols.Sy11a.TestProjects.txt,
    // the list every test project gets.
    public static string TestProjectsListHash { get; } = ReadEmbedded("Sy11aTestProjectsListHash");

    // Hash of src/Sy11a.Analyzers/buildTransitive/BannedSymbols.Production.txt,
    // the list every production project (no test flag, no tier) gets.
    public static string ProductionListHash { get; } = ReadEmbedded("Sy11aProductionListHash");

    private static string ReadEmbedded(string key)
    {
        Assembly assembly = typeof(AuditedSdk).Assembly;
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
