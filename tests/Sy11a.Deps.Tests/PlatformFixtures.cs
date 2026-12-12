using Sy11a.Deps.Cli;
using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// Installed platforms for the <c>host</c> seam: listings built in memory, so that no test depends on the dotnet installed on
/// the machine. The directories are the ones dotnet would list under the root; nothing is created on disk.
/// </summary>
internal static class PlatformFixtures
{
    public const string NetCoreApp = "Microsoft.NETCore.App";

    public const string AspNetCoreApp = "Microsoft.AspNetCore.App";

    /// <summary>
    /// The fixture mirror's latest patch of the 10.0 channel.
    /// </summary>
    public const string LatestRuntime = "10.0.14";

    /// <summary>
    /// A fake dotnet root that exists nowhere.
    /// </summary>
    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "sy11a-deps-fake-dotnet", "dotnet-root");

    public static InstalledFramework Framework(string root, string name, string version)
        => new(name, version, Path.Combine(root, "shared", name, version));

    public static InstalledSdk Sdk(string root, string version) => new(version, Path.Combine(root, "sdk", version));

    /// <summary>
    /// A listing of the given runtimes (Microsoft.NETCore.App) and SDKs under <see cref="Root"/>.
    /// </summary>
    public static PlatformListing Of(string[] runtimes, string[] sdks, string? root = null)
    {
        string at = root ?? Root;
        return new PlatformListing(
            at,
            [.. runtimes.Select(version => Framework(at, NetCoreApp, version))],
            [.. sdks.Select(version => Sdk(at, version))]);
    }

    /// <summary>
    /// A listing of the given frameworks (name and version) and the latest SDK of the fixture mirror under <see cref="Root"/>.
    /// </summary>
    public static PlatformListing WithFrameworks((string Name, string Version)[] frameworks)
    {
        return new PlatformListing(
            Root,
            [.. frameworks.Select(framework => Framework(Root, framework.Name, framework.Version))],
            [Sdk(Root, "10.0.403")]);
    }

    /// <summary>
    /// The fixture mirror's latest patch of the 10.0 channel: nothing is behind and nothing is near its end of support.
    /// </summary>
    public static PlatformListing AtLatest() => Of([LatestRuntime], ["10.0.403"]);

    public static HostOptions Seam(PlatformListing listing) => new(() => listing);

    public static HostOptions Seam(Func<PlatformListing> read) => new(read);

    public static HostOptions AtLatestSeam() => Seam(AtLatest());
}
