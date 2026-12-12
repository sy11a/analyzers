using System.Runtime.Versioning;
using Sy11a.Deps.Inputs;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The platform listing starts its dotnet through the shared busy-file retry (#1222): a root whose <c>dotnet</c> is still
/// open for writing fails its first start with a real ETXTBSY, and the listing is read on the next attempt. The writer is
/// released inside the pause between the attempts (the seam of the synchronous retry), so no timer decides which attempt
/// sees the busy file. The fake dotnet is a shell script, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class DotnetListingTextFileBusyTests : IDisposable
{
    private static readonly TimeSpan _generous = TimeSpan.FromSeconds(30);

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-listing-busy-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ABusyDotnet_IsStartedAgainAndTheListingIsRead()
    {
        string body = "case \"$1\" in\n"
            + "--list-runtimes) printf '%s\\n' \"Microsoft.NETCore.App 10.0.6 [" + _root + "/shared/Microsoft.NETCore.App]\" ;;\n"
            + "--list-sdks) printf '%s\\n' \"10.0.106 [" + _root + "/sdk]\" ;;\n"
            + "esac";
        using FileStream writer = BusyExecutable.Create(_root, "dotnet", body, out _);
        List<TimeSpan> pauses = [];

        PlatformListing listing = DotnetListing.Read(_root, _generous, pause =>
        {
            pauses.Add(pause);
            writer.Dispose();
        });

        Assert.Equal([TimeSpan.FromMilliseconds(10)], pauses);
        Assert.Equal([new InstalledFramework("Microsoft.NETCore.App", "10.0.6", Path.Combine(_root, "shared", "Microsoft.NETCore.App", "10.0.6"))], listing.Frameworks);
        Assert.Equal([new InstalledSdk("10.0.106", Path.Combine(_root, "sdk", "10.0.106"))], listing.Sdks);
    }
}
