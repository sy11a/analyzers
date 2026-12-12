using System.Runtime.Versioning;
using Sy11a.Gate;
using static Sy11a.Gate.ProcessTests.UnixTrustModes;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1426: the walk of OwnedDirectoryChain from "/" on real directories under a fresh user-only fixture below /tmp, with the
/// modes the runner can set (o+w, g+w of the private group, a missing sticky bit, a 1777 parent), a link and a file on the
/// way, and a component the walk cannot open. The judges on stated facts (another owner, root, a foreign group) are the
/// small tier's OwnedDirectoryChainTests. The rows need the host's own "/" chain - in the small tier's user namespace "/"
/// reads as the overflow uid and every walk is refused there - so they live in this tier, which runs outside it.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class OwnedDirectoryChainWalkTests : IDisposable
{
    private readonly string _root = Path.Combine("/tmp", "sy11a-chain-" + Guid.NewGuid().ToString("N"));

    private static uint Me => UnixIdentity.EffectiveUserId();

    public void Dispose()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(_root, "*", SearchOption.TopDirectoryOnly))
        {
            File.SetUnixFileMode(directory, UserOnly);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AUserOnlyDirectoryUnderAUserOnlyParentBelowTmp_Passes()
    {
        RequireLinux();

        Assert.Null(OwnedDirectoryChain.Refusal(Fixture("pk")));
    }

    [Fact]
    public void ADirectoryEveryAccountCanWrite_IsRefusedNamingItsOwnerAndMode()
    {
        RequireLinux();
        string root = Fixture("pk");
        File.SetUnixFileMode(root, EveryAccountCanWrite);

        Assert.Equal($"{root} (owner {Me}, mode 777) is writable by every account", OwnedDirectoryChain.Refusal(root));
    }

    // Its primary group is the user's private group (umask 002 makes such a root), so the group-write bit is allowed.
    [Fact]
    public void ADirectoryWritableByThePrivateGroupItWasMadeWith_Passes()
    {
        RequireLinux();
        Assert.SkipWhen(TmpEntryOwnership.OwnPrivateGroupId() is null, "the user's primary group is not a private group on this host.");
        string root = Fixture("pk");
        File.SetUnixFileMode(root, GroupCanWrite);

        Assert.Null(OwnedDirectoryChain.Refusal(root));
    }

    [Fact]
    public void AParentEveryAccountCanWriteWithoutTheStickyBit_IsRefusedNamingTheParent()
    {
        RequireLinux();
        string parent = Fixture("open");
        string root = Directory.CreateDirectory(Path.Combine(parent, "pk"), UserOnly).FullName;
        File.SetUnixFileMode(parent, EveryAccountCanWrite);

        Assert.Equal(
            $"{parent} (owner {Me}, mode 777) is writable by other accounts and has no sticky bit, so they can rename or replace the entries in it",
            OwnedDirectoryChain.Refusal(root));
    }

    [Fact]
    public void AUserOnlyDirectoryUnderAStickyParentEveryAccountCanWrite_Passes()
    {
        RequireLinux();
        string parent = Fixture("sticky");
        string root = Directory.CreateDirectory(Path.Combine(parent, "pk"), UserOnly).FullName;
        File.SetUnixFileMode(parent, EveryAccountCanWrite | UnixFileMode.StickyBit);

        Assert.Null(OwnedDirectoryChain.Refusal(root));
    }

    // A link on the way - the directory itself or a parent - is refused by the kernel (O_NOFOLLOW), never followed; a file
    // on the way is refused the same way.
    [Theory]
    [InlineData("root")]
    [InlineData("parent")]
    [InlineData("file")]
    public void ALinkOrAFileOnTheWay_IsRefusedNamingIt(string shape)
    {
        RequireLinux();
        string real = Directory.CreateDirectory(Path.Combine(Fixture("real"), "pk"), UserOnly).FullName;
        string link = Path.Combine(_root, "l");
        string path;
        if (shape is "file")
        {
            File.WriteAllText(link, "not a directory");
            path = Path.Combine(link, "pk");
        }
        else
        {
            _ = Directory.CreateSymbolicLink(link, shape is "root" ? real : Path.GetDirectoryName(real)!);
            path = shape is "root" ? link : Path.Combine(link, "pk");
        }

        Assert.Equal($"{link} is a symbolic link or not a directory, so the check does not follow it", OwnedDirectoryChain.Refusal(path));
    }

    // A component the walk cannot open (missing, or under a parent the user cannot search) is a refusal: a check that did not
    // run is not a pass.
    [Fact]
    public void AComponentTheWalkCannotOpen_IsRefused()
    {
        RequireLinux();
        string missing = Path.Combine(Fixture("present"), "missing");
        string locked = Fixture("locked");
        File.SetUnixFileMode(locked, UnixFileMode.None);

        Assert.StartsWith($"{missing} cannot be opened: ", OwnedDirectoryChain.Refusal(missing), StringComparison.Ordinal);
        Assert.SkipWhen(Me is 0, "root searches a mode-0 directory.");
        Assert.StartsWith($"{Path.Combine(locked, "pk")} cannot be opened: ", OwnedDirectoryChain.Refusal(Path.Combine(locked, "pk")), StringComparison.Ordinal);
    }

    // A user-only directory of the fixture: <root>/<name>, the fixture root itself user-only below /tmp.
    private string Fixture(string name)
    {
        _ = Directory.CreateDirectory(_root, UserOnly);
        return Directory.CreateDirectory(Path.Combine(_root, name), UserOnly).FullName;
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the chain walk reads Linux's libc stat.");
}
