using System.Net.Sockets;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #486-1 through the production entry point <c>BuildSandboxPlan.ForWithNuGetChainAsync</c>: a NuGet feed that the plan does not
/// re-bind (it lies inside a writable root, the repository) is not validated, so a Unix socket inside it refuses nothing; a
/// feed that IS re-bound (outside every writable root) with the same socket still fails closed. Real dotnet, real sockets under
/// /tmp whatever TMPDIR is; Linux only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxPlanBindFilterTests : IDisposable
{
    private const string Bubblewrap = "/usr/bin/bwrap";

    // Under the sandbox's own tmpfs mount, never under Path.GetTempPath(): the validator only judges binds below a tmpfs mount,
    // so a TMPDIR elsewhere (local-ci sets one under ~/.cache) would make the "outside" feed unjudged and the row vacuous.
    private readonly string _root = Directory.CreateDirectory(Path.Combine(BuildSandboxArguments.TmpMount, "sy11a-bindfilter-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly List<Socket> _sockets = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (Socket socket in _sockets)
        {
            socket.Dispose();
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task FeedInsideTheRepositoryHoldingASocket_IsNotValidatedBecauseItIsNeverReBoundAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tmpfs mounts are Linux only");
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string feed = Directory.CreateDirectory(Path.Combine(repository, "feed")).FullName;
        Listen(Path.Combine(feed, "s.sock"));
        await File.WriteAllTextAsync(Path.Combine(repository, "NuGet.config"), NuGetConfig("feed"), Token);
        (BuildRequest request, string runDirectory) = PlanInputs(repository);

        (BuildSandbox _, IReadOnlyList<string> extraBinds) = await BuildSandboxPlan.ForWithNuGetChainAsync(request, runDirectory, Bubblewrap, Token);

        Assert.DoesNotContain(feed, extraBinds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task FeedOutsideEveryWritableRootHoldingASocket_StillFailsClosedAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tmpfs mounts are Linux only");
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string feed = Directory.CreateDirectory(Path.Combine(_root, "outside-feed")).FullName;
        Listen(Path.Combine(feed, "s.sock"));
        await File.WriteAllTextAsync(Path.Combine(repository, "NuGet.config"), NuGetConfig("../outside-feed"), Token);
        (BuildRequest request, string runDirectory) = PlanInputs(repository);

        BuildSandboxException ex = await Assert.ThrowsAsync<BuildSandboxException>(
            async () => await BuildSandboxPlan.ForWithNuGetChainAsync(request, runDirectory, Bubblewrap, Token));

        Assert.Contains("Unix socket", ex.Message, StringComparison.Ordinal);
        Assert.Contains(feed, ex.Message, StringComparison.Ordinal);
    }

    // The full build request of the repository and the run directory the plan is made in.
    private (BuildRequest Request, string RunDirectory) PlanInputs(string repository)
    {
        string dotnet = RealPackages.RealDotnet();
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        string runDir = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        BuildRequest request = BuildRequestBuilder.Full(repository, dotnet, new TrustRoots(packages, Path.GetDirectoryName(dotnet)!, sdkVersion: null, repository));
        return (request, runDir);
    }

    // The repository's NuGet.config: one local source at <paramref name="feed"/>.
    private static string NuGetConfig(string feed)
    {
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="{feed}" />
              </packageSources>
            </configuration>
            """;
    }

    private void Listen(string path)
    {
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _sockets.Add(socket);
        socket.Bind(new UnixDomainSocketEndPoint(path));
        socket.Listen(1);
    }
}
