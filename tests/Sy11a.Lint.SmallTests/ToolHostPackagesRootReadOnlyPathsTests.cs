using System.Runtime.Versioning;
using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1425, #1369 S3, the tool sandboxes' host packages root decision (<see cref="ToolHostPackagesRoot"/>), driven through its seam
/// with the root's real path as <see cref="ToolPackages.ForRun"/> hands it (<see cref="ToolPackages.HostRoot"/>): every root is
/// bound read-only by its real path, created 0700 when missing - under the plan's $HOME too, which the base commit skipped. A
/// blank value is an argument error; a relative or untrusted spelling, a spelling through a link, a value that cannot be
/// resolved, a file system root, a root that is or contains $HOME, one that is or contains a writable root (by its real path or by
/// its spelling), a missing root that cannot be created and a root that is a file are refused. Fixture directories only; the
/// decision is Linux's. #1369 S3-1: a root outside $HOME that the decision binds goes through the #1426 owner-chain walk from
/// "/", which this tier's user namespace refuses ("/" reads as the overflow uid), so the rows that bind one live in the large
/// tier (Sy11a.Gate.ProcessTests, ToolHostPackagesRootTrustTests); the refusals here end before the walk.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ToolHostPackagesRootReadOnlyPathsTests : IDisposable
{
    private const string Subject = "the test sandbox";

    private const string Tag = ", which the restore and load sandboxes read as NuGet's fallback folder,";

    private const string Reference = "(decision 0009, #1369, #1425)";

    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _root = ResolvedPath.Of(Directory.CreateTempSubdirectory("sy11a-host-packages-").FullName);

    public ToolHostPackagesRootReadOnlyPathsTests() => _ = Directory.CreateDirectory(Home);

    private string Home => Path.Combine(_root, "home");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Under(params string[] parts) => Path.Combine([_root, .. parts]);

    private string[] Decide(string configured, params string[] writable) =>
        ToolHostPackagesRoot.ReadOnlyPaths(configured, Home, writable, Subject);

    // The decision is refused; answers the refusal's message.
    private string Refusal(string configured, params string[] writable)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Decide(configured, writable));
        return refusal.Message;
    }

    private static string Unclean(string configured)
        => $"the host packages root {configured}{Tag} is not an absolute, clean path; {Subject} cannot tell which folder to keep read-only; point NUGET_PACKAGES or globalPackagesFolder at a folder reached without links {Reference}";

    [Fact]
    public void ABlankHome_IsAnArgumentError() =>
        _ = Assert.Throws<ArgumentException>(() => ToolHostPackagesRoot.ReadOnlyPaths(Under("pk"), " ", [], Subject));

    [Fact]
    public void NoWritableList_IsAnArgumentError() =>
        _ = Assert.Throws<ArgumentNullException>(() => ToolHostPackagesRoot.ReadOnlyPaths(Under("pk"), Home, null!, Subject));

    [Fact]
    public void ABlankSubject_IsAnArgumentError() =>
        _ = Assert.Throws<ArgumentException>(() => ToolHostPackagesRoot.ReadOnlyPaths(Under("pk"), Home, [], " "));

    // #1369 S3: the root always comes from ToolPackages.ForRun, so a blank one is the caller's error, not "nothing to bind".
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ABlankValue_IsAnArgumentError(string configured) =>
        _ = Assert.ThrowsAny<ArgumentException>(() => Decide(configured));

    // A `.` or `..` segment or a backslash is a spelling the gate does not trust: refused (the base commit bound nothing), and
    // nothing is created.
    [Theory]
    [InlineData("a/../pk")]
    [InlineData("a/./pk")]
    [InlineData("a\\pk")]
    public void AnUntrustedSpelling_IsRefused_AndCreatesNothing(string relative)
    {
        string configured = Under(relative);

        Assert.Equal(Unclean(configured), Refusal(configured));

        Assert.False(Directory.Exists(Under("a")), "an untrusted spelling created a folder");
        Assert.False(Directory.Exists(Under("pk")), "an untrusted spelling created a folder");
    }

    // A relative value would resolve against the gate's working directory: refused, and nothing is created under the fixture.
    [Theory]
    [InlineData("packages")]
    [InlineData("pk/sub")]
    public void ARelativeValue_IsRefused_AndCreatesNothing(string configured)
    {
        Assert.Equal(Unclean(configured), Refusal(configured));

        Assert.Equal(Home, Assert.Single(Directory.GetFileSystemEntries(_root)));
    }

    // A value through a link cycle has no real path: the own-spelling check cannot prove where it is.
    [Fact]
    public void AValueThatCannotBeResolved_IsRefused()
    {
        _ = PlantLinkCycle();
        string configured = Under("cycle-a", "pk");

        string message = Refusal(configured);

        Assert.StartsWith($"the host packages root{Tag} {configured} cannot be resolved to a real path", message, StringComparison.Ordinal);
        Assert.EndsWith("so the gate cannot prove it is where its spelling says (decision 0009, #1404)", message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileSystemRoot_IsRefused()
    {
        Assert.Equal(
            $"the host packages root /{Tag} is a file system root; {Subject} cannot bind it read-only without closing the repository {Reference}",
            Refusal("/"));
    }

    // The root is a writable root, contains one by its real path, or contains one only by its spelling (a link under the root
    // that names a folder elsewhere).
    [Theory]
    [InlineData("equal")]
    [InlineData("contains")]
    [InlineData("contains by its spelling")]
    public void ARootThatIsOrContainsAWritableRoot_IsRefused(string shape)
    {
        string packages = Directory.CreateDirectory(Under("pk")).FullName;
        string writable = shape switch
        {
            "equal" => packages,
            "contains" => Directory.CreateDirectory(Under("pk", "inner")).FullName,
            _ => File.CreateSymbolicLink(Under("pk", "link"), Directory.CreateDirectory(Under("elsewhere")).FullName).FullName,
        };

        string message = Refusal(packages, writable);

        Assert.Equal(
            $"the host packages root {packages}{Tag} is or contains {writable}, a root {Subject} binds writable; a read-only bind would close it, and without one the sandbox could rewrite the host's packages; point NUGET_PACKAGES or globalPackagesFolder at a folder of its own {Reference}",
            message);
    }

    // #1369 S3: under the plan's $HOME and inside no writable root, the root is bound read-only all the same (a home folder
    // the sandbox closes would hide it, a cold ~/.nuget throwaway would cover it), and a missing one is created owner-only. On
    // the base commit nothing was bound and nothing created.
    [Fact]
    public void ARootUnderTheHome_IsBound_AndCreatedOwnerOnlyWhenMissing()
    {
        string configured = Path.Combine(Home, ".nuget", "packages");

        Assert.Equal(configured, Assert.Single(Decide(configured)));

        Assert.True(Directory.Exists(configured), "the root under the home was not created");
        Assert.Equal(UserOnly, File.GetUnixFileMode(configured));
    }

    // A root that is $HOME or contains it would bind over the read-only $HOME and close its throwaways: refused.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARootThatIsOrContainsTheHome_IsRefused(bool isTheHome)
    {
        string configured = isTheHome ? Home : _root;

        Assert.Equal(
            $"the host packages root {configured}{Tag} is $HOME ({Home}) or contains it; {Subject} cannot bind it read-only without closing $HOME's throwaways {Reference}",
            Refusal(configured));
    }

    // Under the plan's $HOME but inside a writable root of the plan: bound read-only, created when missing.
    [Fact]
    public void ARootUnderTheHomeInsideAWritableRoot_IsBound()
    {
        string writable = Directory.CreateDirectory(Path.Combine(Home, "work")).FullName;
        string configured = Path.Combine(writable, "packages");

        Assert.Equal(configured, Assert.Single(Decide(configured, writable)));

        Assert.True(Directory.Exists(configured), "the root was not created");
    }

    // #1369 S3: the caller hands the real path (ToolPackages.ForRun), so a spelling through a link is one swapped in since:
    // refused, never followed (the base commit bound the link's target).
    [Fact]
    public void ARootSpelledThroughALink_IsRefused()
    {
        string real = Directory.CreateDirectory(Under("real-pk")).FullName;
        string configured = File.CreateSymbolicLink(Under("pk-link"), real).FullName;

        Assert.Equal(
            $"the host packages root{Tag} {configured} resolves to {real}, not to its own spelling; {Subject} binds it read-only and NuGet reads it by that path, and code in an earlier sandbox may have swapped a part of it for a link, so the next use would reach what the link names; point NUGET_PACKAGES or globalPackagesFolder at a folder reached without links (decision 0009, #1404)",
            Refusal(configured));
    }

    // The missing root's parent takes no new entries: the creation fails, and the refusal names the root.
    [Fact]
    public void AMissingRootThatCannotBeCreated_IsRefused()
    {
        Assert.SkipWhen(GateSeamScope.Me is 0, "root creates a folder whatever its parent's mode");
        string parent = Directory.CreateDirectory(Under("locked")).FullName;
        string configured = Path.Combine(parent, "pk");
        File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            string message = Refusal(configured);

            Assert.StartsWith($"the host packages root {configured}{Tag} is missing and cannot be created: ", message, StringComparison.Ordinal);
            Assert.EndsWith($"; {Subject} cannot keep the host's packages read-only {Reference}", message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(parent, UserOnly);
        }
    }

    [Fact]
    public void ARootThatIsAFile_IsRefused()
    {
        string configured = Under("pk");
        File.WriteAllText(configured, "not a folder");

        Assert.Equal(
            $"the host packages root {configured}{Tag} is not a real directory; {Subject} binds it read-only only when it is a directory of the gate's own account {Reference}",
            Refusal(configured));
    }

    // Two links naming each other under the fixture root; answers the first.
    private string PlantLinkCycle()
    {
        string first = Under("cycle-a");
        _ = File.CreateSymbolicLink(first, Under("cycle-b"));
        _ = File.CreateSymbolicLink(Under("cycle-b"), first);
        return first;
    }
}
