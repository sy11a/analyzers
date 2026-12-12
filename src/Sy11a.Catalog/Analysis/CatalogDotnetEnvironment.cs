using System.Diagnostics;
using Sy11a.Gate;

namespace Sy11a.Catalog.Analysis;

// The environment of every dotnet child the catalog starts (#1219, ruling 5
// of the 2026-11-08 regroup): the audit build and both starts of the
// analyzer-list probe. GateEnvironment's closed allowlist, the one the Lint
// build, the restore and the project-graph read take: the inherited
// environment is erased, so no MSBuild env-to-property override (an
// MSBuildExtensionsPath in any case, an MSBUILDADDITIONALSDKRESOLVERSFOLDER,
// a CustomBeforeMicrosoftCommonTargets) and no loader or runtime word
// reaches the child, and PATH is the trusted dotnet folder plus the system
// folders. On top of it, the catalog's own words: the three dotnet CLI
// switches it always set, and NUGET_HTTP_CACHE_PATH when the catalog's own
// process has one as a full path (a relative one would resolve against the
// child's own directory) — the http cache of the restore, a cache directory
// and not a program, which the test fixtures make private per run (#399).
internal static class CatalogDotnetEnvironment
{
    private const string HttpCacheName = "NUGET_HTTP_CACHE_PATH";

    public static void Apply(ProcessStartInfo startInfo, string dotnetPath)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(dotnetPath);

        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        if (Environment.GetEnvironmentVariable(HttpCacheName) is { Length: > 0 } httpCache
            && Path.IsPathFullyQualified(httpCache))
        {
            startInfo.Environment[HttpCacheName] = httpCache;
        }

        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
    }
}
