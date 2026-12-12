namespace Sy11a.Lint.Report;

// The two package sources the lint allows. Shared by BuildFileXmlScanner
// (the repository nuget.config shape check, R-037) and InjectPackages (the
// trusted-source restore in profile mode, R-023). nuget.org is canonical
// for every trusted analyzer id except sy11a.analyzers, which lives on the
// sy11a GitHub Packages feed. Compared OrdinalIgnoreCase after trimming;
// no trailing-slash normalisation (the value must be exactly one of the two).
internal static class TrustedSources
{
    public const string NuGetOrgUrl = "https://api.nuget.org/v3/index.json";
    public const string Sy11aGitHubUrl = "https://nuget.pkg.github.com/sy11a/index.json";
    public const string Sy11aAnalyzersPackageId = "sy11a.analyzers";

    // The fallback key the sy11a feed is added under when `dotnet nuget list source`
    // does not name the URL. The user's credentials are matched by this key.
    public const string Sy11aFallbackKey = "sy11a";
}