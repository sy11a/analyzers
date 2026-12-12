using System.Runtime.Versioning;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The review of b2ea59c0c: the *at calls of UnixDescriptor take one name component. MakeDirectoryAt and OpenDirectoryAt throw
/// ArgumentException on an empty name, ".", "..", a name with a '/' (the kernel would walk it, following a link on the way) or
/// an embedded NUL (the kernel would read a shorter name than the one checked); a plain name is made and opened. Real file
/// system, Linux only (the descriptors are Linux's libc).
/// </summary>
public sealed class UnixDescriptorComponentTests
{
    private const uint Mode0700 = 0x1C0;

    public static TheoryData<string> NotOneComponent => [string.Empty, ".", "..", "a/b", "a\0b"];

    [Theory]
    [MemberData(nameof(NotOneComponent))]
    public void MakeDirectoryAt_ANameThatIsNotOneComponent_Throws(string name)
    {
        RequireLinux();
        using TempDirectory root = new();
        _ = Directory.CreateDirectory(root.Combine("a"));
        using UnixDescriptor anchor = OpenAnchor(root.Path);

        _ = Assert.Throws<ArgumentException>(() => UnixDescriptor.MakeDirectoryAt(anchor, name, Mode0700));

        Assert.False(Directory.Exists(root.Combine("a", "b")));
    }

    [Theory]
    [MemberData(nameof(NotOneComponent))]
    public void OpenDirectoryAt_ANameThatIsNotOneComponent_Throws(string name)
    {
        RequireLinux();
        using TempDirectory root = new();
        _ = Directory.CreateDirectory(root.Combine("a", "b"));
        using UnixDescriptor anchor = OpenAnchor(root.Path);

        _ = Assert.Throws<ArgumentException>(() =>
        {
            using UnixDescriptor opened = UnixDescriptor.OpenDirectoryAt(anchor, name, out _);
        });
    }

    [Fact]
    public void APlainName_IsMadeAndOpened()
    {
        RequireLinux();
        using TempDirectory root = new();
        using UnixDescriptor anchor = OpenAnchor(root.Path);

        Assert.Equal(0, UnixDescriptor.MakeDirectoryAt(anchor, "made", Mode0700));
        using UnixDescriptor opened = UnixDescriptor.OpenDirectoryAt(anchor, "made", out int errno);

        Assert.False(opened.IsInvalid);
        Assert.Equal(0, errno);
        Assert.True(Directory.Exists(root.Combine("made")));
    }

    // The walk's O_PATH opens ask no read permission: a directory the user may search and write but not read (0300) is
    // opened by OpenWalkAnchor and OpenWalkDirectoryAt, and a directory is made inside it.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ASearchOnlyDirectory_IsOpenedByTheWalkOpens()
    {
        RequireLinux();
        using TempDirectory root = new();
        string searchOnly = Directory.CreateDirectory(root.Combine("search-only")).FullName;
        File.SetUnixFileMode(searchOnly, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using UnixDescriptor anchor = UnixDescriptor.OpenWalkAnchor(searchOnly, out int anchorErrno);
            Assert.False(anchor.IsInvalid);
            Assert.Equal(0, anchorErrno);

            using UnixDescriptor parent = UnixDescriptor.OpenWalkAnchor(root.Path, out _);
            using UnixDescriptor below = UnixDescriptor.OpenWalkDirectoryAt(parent, "search-only", out int belowErrno);
            Assert.False(below.IsInvalid);
            Assert.Equal(0, belowErrno);

            Assert.Equal(0, UnixDescriptor.MakeDirectoryAt(below, "made", Mode0700));
            Assert.True(Directory.Exists(Path.Combine(searchOnly, "made")));
        }
        finally
        {
            File.SetUnixFileMode(searchOnly, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static UnixDescriptor OpenAnchor(string path)
    {
        UnixDescriptor anchor = UnixDescriptor.OpenAnchor(path, out int errno);
        Assert.False(anchor.IsInvalid, "errno " + errno.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return anchor;
    }

    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the descriptors are Linux's libc");
}
