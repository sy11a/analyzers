using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The path comparisons of the tree walk (case 0009 R-002, #794): whole segments, a trailing separator does not matter, equal is not under,
/// the case counts only where the file system ignores it, and the prefix of the device namespace counts for nothing.
/// </summary>
public sealed class PathBoundaryTests
{
    private static string Full(string path) => Path.GetFullPath(path);

    // #1043: a root with a trailing separator (and "/" itself) is the prefix as written, never "root//".
    [Theory]
    [InlineData("/a", "/", true)]
    [InlineData("/", "/", true)]
    [InlineData("/a", "/b/", false)]
    [InlineData("/a/", "/a", true)]
    public void PathHelperEqualsOrUnder_HandlesRootsWithATrailingSeparator(string path, string root, bool expected)
        => Assert.Equal(expected, PathHelper.EqualsOrUnder(path, root, StringComparison.Ordinal));

    [Theory]
    [InlineData("/a/b", "/a/b", true)]
    [InlineData("/a/b/", "/a/b", true)]
    [InlineData("/a/b", "/a/b/", true)]
    [InlineData("/a/b/../b", "/a/b", true)]
    [InlineData("/a/b", "/a/bc", false)]
    [InlineData("/a/b", "/a/b/c", false)]
    public void SamePath_ComparesNormalisedPaths(string a, string b, bool expected)
        => Assert.Equal(expected, PathBoundary.SamePath(Full(a), Full(b)));

    [Theory]
    [InlineData("/a/b/c", "/a/b", true)]
    [InlineData("/a/b/c", "/a/b/", true)]
    [InlineData("/a/b/c/d", "/", true)]
    [InlineData("/a/b/c/", "/a/b", true)]
    [InlineData("/a/bc", "/a/b", false)]
    [InlineData("/a/b", "/a/b", false)]
    [InlineData("/a/b/", "/a/b", false)]
    [InlineData("/a/b", "/a/b/c", false)]
    [InlineData("/a/b/../c", "/a/b", false)]
    public void IsUnderPath_NeedsAWholeSegmentParent(string path, string directory, bool expected)
        => Assert.Equal(expected, PathBoundary.IsUnderPath(Full(path), Full(directory)));

    [Theory]
    [InlineData("/a/b", "/a/b", true)]
    [InlineData("/a/b/c", "/a/b", true)]
    [InlineData("/a/bc", "/a/b", false)]
    [InlineData("/a", "/a/b", false)]
    public void IsAtOrUnder_IsTheDirectoryItselfOrAWholeSegmentBelowIt(string path, string directory, bool expected)
        => Assert.Equal(expected, PathBoundary.IsAtOrUnder(Full(path), Full(directory)));

    [Fact]
    public void TheCaseOfANameCountsOnlyWhereTheFileSystemIgnoresIt()
    {
        bool ignoresCase = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

        Assert.Equal(ignoresCase, PathBoundary.SamePath(Full("/a/b"), Full("/a/B")));
        Assert.Equal(ignoresCase, PathBoundary.IsUnderPath(Full("/a/B/c"), Full("/a/b")));
        Assert.Equal(ignoresCase, PathBoundary.IsAtOrUnder(Full("/a/B"), Full("/a/b")));
    }

    [Fact]
    public void TheComparisonIgnoresTheCaseExactlyWhereTheFileSystemDoes()
    {
        StringComparison expected = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        Assert.Equal(expected, PathBoundary.Comparison);
    }

    [Fact]
    public void OnWindowsThePrefixOfTheDeviceNamespaceCountsForNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the device namespace is Windows");

        Assert.True(PathBoundary.SamePath(@"\\?\C:\repo", @"C:\repo"));
        Assert.True(PathBoundary.SamePath(@"\\.\C:\repo", @"C:\repo"));
        Assert.True(PathBoundary.SamePath(@"\\?\UNC\server\share", @"\\server\share"));
        Assert.True(PathBoundary.IsUnderPath(@"\\?\C:\repo\docs", @"C:\repo"));
        Assert.True(PathBoundary.IsUnderPath(@"C:\repo\docs", @"\\?\C:\repo"));
        Assert.True(PathBoundary.IsAtOrUnder(@"\\?\UNC\server\share\docs", @"\\server\share"));
        Assert.False(PathBoundary.IsUnderPath(@"\\?\C:\repository", @"C:\repo"));
    }

    [Fact]
    public void ANullArgumentIsRefused()
    {
        Action[] calls =
        [
            () => PathBoundary.SamePath(null!, "a"),
            () => PathBoundary.SamePath("a", null!),
            () => PathBoundary.IsUnderPath(null!, "a"),
            () => PathBoundary.IsUnderPath("a", null!),
        ];

        Assert.All(calls, call => Assert.Throws<ArgumentNullException>(call));
    }
}
