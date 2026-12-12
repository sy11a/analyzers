using System.Diagnostics;
using Sy11a.Catalog.Analysis;
using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The catalog's dotnet children (#1219): the audit build and both starts of the analyzer-list probe take the closed
/// allowlist, so an MSBuild redirection planted in the catalog's own environment, in any case, does not reach them. The
/// rows read the start info, so no process starts; the process environment is global, so they share its collection.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CatalogDotnetChildrenEnvironmentTests : IDisposable
{
    private const string Planted = "/checkout/hostile-msbuild";

    private const string DotnetPath = "/usr/share/dotnet/dotnet";

    private const string HttpCacheName = "NUGET_HTTP_CACHE_PATH";

    private static readonly string[] _plantedNames =
    [
        "MSBuildExtensionsPath",
        "msbuildextensionspath",
        "MSBuildExtensionsPath32",
        "MSBUILDADDITIONALSDKRESOLVERSFOLDER",
        "MSBUILDADDITIONALSDKRESOLVERSFOLDER_NETCORE",
        "CustomBeforeMicrosoftCommonTargets",
        "BASH_FUNC_hostile%%",
    ];

    private readonly Dictionary<string, string?> _original = [with(global::System.StringComparer.Ordinal)];

    public CatalogDotnetChildrenEnvironmentTests()
    {
        foreach (string name in _plantedNames.Append(HttpCacheName))
        {
            _original[name] = Environment.GetEnvironmentVariable(name);
        }

        foreach (string name in _plantedNames)
        {
            Environment.SetEnvironmentVariable(name, Planted);
        }

        Environment.SetEnvironmentVariable(HttpCacheName, "/run/private-http-cache");
    }

    public void Dispose()
    {
        foreach (KeyValuePair<string, string?> entry in _original)
        {
            Environment.SetEnvironmentVariable(entry.Key, entry.Value);
        }
    }

    public static TheoryData<string> Children => ["audit-build", "probe-version", "probe-msbuild"];

    private static ProcessStartInfo StartInfoOf(string child)
    {
        string root = Path.GetTempPath();
        return child switch
        {
            "audit-build" => AuditBuildRunner.BuildDotnetBuildStartInfo(
                DotnetPath, root, Path.Combine(root, "x.slnx"), Path.Combine(root, "t.targets"), root, usePolicy: false),
            "probe-version" => AnalyzerListProbe.CreateVersionStartInfo(DotnetPath, root),
            "probe-msbuild" => AnalyzerListProbe.CreateMsbuildStartInfo(DotnetPath, Path.Combine(root, "Probe.csproj")),
            _ => throw new ArgumentOutOfRangeException(nameof(child), child, "unknown child"),
        };
    }

    // 1. No planted MSBuild redirection reaches the child, whatever its case, and no exported shell function either.
    [Theory]
    [MemberData(nameof(Children))]
    public void APlantedMsbuildRedirectionInAnyCaseDoesNotReachTheChild(string child)
    {
        ProcessStartInfo startInfo = StartInfoOf(child);

        Assert.All(
            startInfo.Environment.Keys,
            key => Assert.DoesNotContain(key, _plantedNames, StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(Planted, startInfo.Environment.Values, StringComparer.Ordinal);
    }

    // 2. The PATH is the allowlist's: the trusted dotnet folder first, then the system folders, nothing inherited.
    [Theory]
    [MemberData(nameof(Children))]
    public void ThePathIsTheTrustedDotnetFolderAndTheSystemFolders(string child)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        ProcessStartInfo startInfo = StartInfoOf(child);

        Assert.Equal("/usr/share/dotnet:/usr/bin:/bin", startInfo.Environment["PATH"]);
    }

    // 3. The catalog's own words stay: the dotnet CLI switches and the private http cache of the restore.
    [Theory]
    [MemberData(nameof(Children))]
    public void TheCatalogsOwnWordsReachTheChild(string child)
    {
        ProcessStartInfo startInfo = StartInfoOf(child);

        Assert.Equal("1", startInfo.Environment["DOTNET_NOLOGO"]);
        Assert.Equal("1", startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        Assert.Equal("/run/private-http-cache", startInfo.Environment[HttpCacheName]);
    }

    // 4. A relative http cache path is not forwarded: the child would resolve it against its own working directory.
    [Theory]
    [MemberData(nameof(Children))]
    public void ARelativeHttpCachePathIsNotForwardedToTheChild(string child)
    {
        Environment.SetEnvironmentVariable(HttpCacheName, "relative/http-cache");

        ProcessStartInfo startInfo = StartInfoOf(child);

        Assert.False(startInfo.Environment.ContainsKey(HttpCacheName));
    }
}
