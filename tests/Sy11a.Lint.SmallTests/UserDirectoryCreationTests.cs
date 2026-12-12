using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1417, the review's m1: the outside packages root's missing directories made without following a link (UserDirectoryCreation).
/// The way is walked from "/" with O_NOFOLLOW directory descriptors and every missing name is made with mkdirat inside its
/// parent's descriptor, so every created level is 0700 and owned by the user; a link or a file where a directory is expected is
/// refused, and nothing is made at a link's target; a chain that is all there is left as it is.
/// </summary>
public sealed class UserDirectoryCreationTests : IDisposable
{
    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const uint PermissionBits = 0xFFF;
    private const uint Mode0700 = 0x1C0;

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-user-dir-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void EveryMissingLevel_IsMadeUserOnlyAndOwnedByTheUser()
    {
        RequireLinux();
        string[] levels = [Path.Combine(_root, "a"), Path.Combine(_root, "a", "b"), Path.Combine(_root, "a", "b", "c")];

        Assert.Null(UserDirectoryCreation.CreateMissing(levels[^1], UserOnly));

        Assert.NotEmpty(levels);
        Assert.All(levels, level =>
        {
            (uint uid, uint mode) = Assert.NotNull(UnixStat.TryLStatOwnerAndMode(level));
            Assert.True(UnixStat.IsDirectory(mode), level);
            Assert.Equal(Mode0700, mode & PermissionBits);
            Assert.Equal(RootUserAdvisory.EffectiveUserId(), uid);
        });
    }

    // The review of b2ea59c0c, A: an ancestor the user may search and write but not read (0300, -wx) is walked as mkdir by path
    // walks it - the walk opens O_PATH descriptors, which ask no read permission - and every level made below it is 0700 and
    // owned by the user.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ASearchOnlyAncestor_IsWalkedAndTheLevelsBelowItAreMadeUserOnly()
    {
        RequireLinux();
        string ancestor = Directory.CreateDirectory(Path.Combine(_root, "search-only")).FullName;
        string[] levels = [Path.Combine(ancestor, "a"), Path.Combine(ancestor, "a", "b")];
        File.SetUnixFileMode(ancestor, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            Assert.Null(UserDirectoryCreation.CreateMissing(levels[^1], UserOnly));

            Assert.NotEmpty(levels);
            Assert.All(levels, level =>
            {
                (uint uid, uint mode) = Assert.NotNull(UnixStat.TryLStatOwnerAndMode(level));
                Assert.True(UnixStat.IsDirectory(mode), level);
                Assert.Equal(Mode0700, mode & PermissionBits);
                Assert.Equal(RootUserAdvisory.EffectiveUserId(), uid);
            });
        }
        finally
        {
            File.SetUnixFileMode(ancestor, UserOnly);
        }
    }

    // A chain that is all there is no creation: no reason, and the existing directories keep their own mode.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AnAlreadyExistingRealChain_IsFineAndKeepsItsMode()
    {
        RequireLinux();
        string path = Directory.CreateDirectory(Path.Combine(_root, "a", "b")).FullName;
        File.SetUnixFileMode(path, UserOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);

        Assert.Null(UserDirectoryCreation.CreateMissing(path, UserOnly));

        Assert.Equal(UserOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, File.GetUnixFileMode(path));
    }

    // The race the review names, the link planted before the walk reaches it: a symbolic link at a level's name (to a real
    // directory, or dangling) is refused, never followed - nothing is made at its target, nor the target itself.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALinkAtALevelsName_IsRefusedAndNothingIsMadeAtItsTarget(bool dangling)
    {
        RequireLinux();
        string target = Path.Combine(_root, "target");
        if (!dangling)
        {
            _ = Directory.CreateDirectory(target);
        }

        string link = Path.Combine(_root, "link");
        _ = Directory.CreateSymbolicLink(link, target);

        string reason = Assert.IsType<string>(UserDirectoryCreation.CreateMissing(Path.Combine(link, "b", "c"), UserOnly));

        Assert.Contains($"{link} is a symbolic link or not a directory, so the creation does not follow it", reason, StringComparison.Ordinal);
        Assert.Equal(!dangling, Directory.Exists(target));
        Assert.False(Directory.Exists(Path.Combine(target, "b")));
    }

    // The path's own last name a link to a directory: refused, not taken as the directory.
    [Fact]
    public void ALinkAtTheLastName_IsRefused()
    {
        RequireLinux();
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        string link = Path.Combine(_root, "a", "root");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        _ = Directory.CreateSymbolicLink(link, target);

        string reason = Assert.IsType<string>(UserDirectoryCreation.CreateMissing(link, UserOnly));

        Assert.Contains($"{link} is a symbolic link or not a directory", reason, StringComparison.Ordinal);
    }

    // A file standing where a directory is expected, on the way or at the last name, is refused.
    [Theory]
    [InlineData("file", "file/b")]
    [InlineData("file", "file")]
    public void AFileWhereADirectoryIsExpected_IsRefused(string fileRelative, string pathRelative)
    {
        RequireLinux();
        string file = Path.Combine(_root, fileRelative);
        File.WriteAllText(file, "not a directory");

        string reason = Assert.IsType<string>(UserDirectoryCreation.CreateMissing(Path.Combine(_root, pathRelative), UserOnly));

        Assert.Contains($"{file} is a symbolic link or not a directory", reason, StringComparison.Ordinal);
        Assert.True(File.Exists(file));
    }

    // The descriptor walk is the Linux creation; off Linux the directories are made by path.
    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the no-follow creation is Linux only");
}
