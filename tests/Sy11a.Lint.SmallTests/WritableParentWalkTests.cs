using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1447, the walk that finds the first folder above a directory the gate's account can write
/// (<see cref="WritableParentWalk.FirstWritableParent"/>): a fixture directory answers a folder at or above the fixture root
/// (the fixture root is the account's own), the host's root-only chain answers none, and a link on the way above every writable folder is refused in the
/// caller's words, never followed. Linux only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class WritableParentWalkTests : IDisposable
{
    private const string Refused = "refused: ";

    private readonly string _root = ResolvedPath.Of(Directory.CreateTempSubdirectory("sy11a-writable-parent-").FullName);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string? Walk(string path) => WritableParentWalk.FirstWritableParent(path, reason => Refused + reason);

    [Fact]
    public void AFixtureDirectory_AnswersAFolderAtOrAboveTheFixtureRoot()
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "a", "b")).FullName;

        string parent = Assert.IsType<string>(Walk(directory));

        Assert.True(SandboxHomeGuards.EqualsOrUnder(_root, parent), $"{parent} is not the fixture root or above it");
        Assert.True(Directory.Exists(parent), parent);
    }

    [Fact]
    public void ARootOnlyChain_AnswersNone() => Assert.Null(Walk(RootOnlyDirectory.Find()));

    // A link directly under "/" (the merged /usr layout's /lib), above every folder the account can write: the walk does not
    // follow it, and refuses in the caller's words.
    [Fact]
    public void ALinkOnTheWay_IsRefused_NotFollowed()
    {
        (string link, string below) = RootOnlyDirectory.LinkUnderRoot();

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Walk(below));

        Assert.Equal($"{Refused}{link} is a symbolic link or not a directory, so the check does not follow it", refusal.Message);
    }

    [Fact]
    public void ABlankPath_IsAnArgumentError() =>
        _ = Assert.ThrowsAny<ArgumentException>(() => WritableParentWalk.FirstWritableParent(" ", reason => reason));
}
