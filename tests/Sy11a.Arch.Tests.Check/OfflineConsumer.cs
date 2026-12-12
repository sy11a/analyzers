using System.Runtime.Versioning;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The pieces of a consumer the gate can restore with no package source (#1369): a warm test-owned home and a project file on
/// this SDK's own target framework. Shared by the load and restore rows of this project and the in-process load rows of
/// Sy11a.Arch.Tests.Profile, which links this file.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class OfflineConsumer
{
    /// <summary>
    /// A home a real host would have after its first <c>dotnet</c> run: the SDKs' first-use sentinels and a user NuGet.Config
    /// (with no source) - the restore sandbox binds <c>$HOME</c> read-only, and the CLI and NuGet write both on a cold home.
    /// </summary>
    public static string WarmHome(string home, string dotnet)
    {
        _ = Directory.CreateDirectory(Path.Combine(home, ".nuget", "packages"));
        string nuget = Directory.CreateDirectory(Path.Combine(home, ".nuget", "NuGet")).FullName;
        File.WriteAllText(Path.Combine(nuget, "NuGet.Config"), "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n  </packageSources>\n</configuration>\n");
        string sentinels = Directory.CreateDirectory(Path.Combine(home, ".dotnet")).FullName;
        foreach (string sdk in Directory.EnumerateDirectories(Path.Combine(Path.GetDirectoryName(dotnet)!, "sdk")))
        {
            string version = Path.GetFileName(sdk);
            foreach (string suffix in (string[])[".dotnetFirstUseSentinel", ".toolpath.sentinel", ".aspNetCertificateSentinel"])
            {
                File.WriteAllText(Path.Combine(sentinels, version + suffix), string.Empty);
            }
        }

        return home;
    }

    /// <summary>
    /// A project file on this SDK's own target framework with <paramref name="body"/> before the closing tag: its reference pack
    /// ships with the SDK, so the restore works offline under a test-owned home with no package source.
    /// </summary>
    public static string Project(string body)
        => "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>disable</ImplicitUsings>\n  </PropertyGroup>\n" + body + "</Project>\n";
}
