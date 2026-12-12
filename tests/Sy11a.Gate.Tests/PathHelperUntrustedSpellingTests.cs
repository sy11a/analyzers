namespace Sy11a.Gate.Tests;

/// <summary>
/// <see cref="PathHelper.TryFindUntrustedSpelling"/>: a raw path with a '.' or '..' segment, or on Unix a backslash, names a
/// different file than its folded form, so the trust checks refuse it (#841).
/// </summary>
public sealed class PathHelperUntrustedSpellingTests
{
    [Theory]
    [InlineData("/a/../b")]
    [InlineData("/a/./b")]
    [InlineData("../b")]
    [InlineData("./b")]
    [InlineData("/a/b/..")]
    [InlineData("/a/b/.")]
    [InlineData("..")]
    [InlineData(".")]
    public void ADotOrDotDotSegment_IsARelativeSegment(string path)
    {
        Assert.True(PathHelper.TryFindUntrustedSpelling(path, out UntrustedSpelling reason));
        Assert.Equal(UntrustedSpelling.RelativeSegment, reason);
        Assert.True(PathHelper.HasUntrustedSpelling(path));
    }

    [Theory]
    [InlineData("/a/b/c.dll")]
    [InlineData("/a/.hidden/b")]
    [InlineData("/a/b..c/d")]
    [InlineData("/a/...")]
    [InlineData("a/b")]
    [InlineData("")]
    public void ACleanOrEmptyPath_HasNoUntrustedSpelling(string path)
    {
        Assert.False(PathHelper.TryFindUntrustedSpelling(path, out UntrustedSpelling reason));
        Assert.Equal(UntrustedSpelling.None, reason);
        Assert.False(PathHelper.HasUntrustedSpelling(path));
    }

    [Theory]
    [InlineData("/a\\b")]
    [InlineData("\\a")]
    [InlineData("/packages\\id\\1.0\\analyzers\\X.dll")]
    [InlineData("/a/b\\")]
    public void OnUnix_ABackslash_IsTheBackslashSpelling(string path)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.True(PathHelper.TryFindUntrustedSpelling(path, out UntrustedSpelling reason));
        Assert.Equal(UntrustedSpelling.Backslash, reason);
        Assert.True(PathHelper.HasUntrustedSpelling(path));
    }

    [Theory]
    [InlineData("../x\\y")]
    [InlineData("/a/../b\\c")]
    [InlineData("/a\\b/./c")]
    public void OnUnix_ARelativeSegmentWinsOverABackslash(string path)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.True(PathHelper.TryFindUntrustedSpelling(path, out UntrustedSpelling reason));
        Assert.Equal(UntrustedSpelling.RelativeSegment, reason);
    }

    // No '/'-separated segment is '.' or '..' here: the dots sit inside a backslash-joined name.
    [Theory]
    [InlineData("/a\\../b")]
    [InlineData("a\\..\\b")]
    [InlineData("..\\x")]
    public void OnUnix_DotsInsideABackslashJoinedName_AreTheBackslashSpelling(string path)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.True(PathHelper.TryFindUntrustedSpelling(path, out UntrustedSpelling reason));
        Assert.Equal(UntrustedSpelling.Backslash, reason);
    }

    [Theory]
    [InlineData("a\\..\\b")]
    [InlineData("C:\\a\\.\\b")]
    public void OnWindows_ABackslashIsASeparatorSoItsSegmentsAreChecked(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "a backslash is an ordinary name character on Unix");

        Assert.True(PathHelper.TryFindUntrustedSpelling(path, out UntrustedSpelling reason));
        Assert.Equal(UntrustedSpelling.RelativeSegment, reason);
    }

    [Fact]
    public void OnWindows_ABackslashPathWithoutRelativeSegments_IsClean()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "a backslash is an ordinary name character on Unix");

        Assert.False(PathHelper.HasUntrustedSpelling("C:\\a\\b\\c.dll"));
    }

    [Theory]
    [InlineData(UntrustedSpelling.RelativeSegment, "contains a '.' or '..' segment")]
    [InlineData(UntrustedSpelling.Backslash, "contains '\\', which is not a path separator on this platform")]
    public void DescribeUntrustedSpelling_NamesTheReason(UntrustedSpelling reason, string expected) =>
        Assert.Equal(expected, PathHelper.DescribeUntrustedSpelling(reason));

    [Theory]
    [InlineData(UntrustedSpelling.None)]
    [InlineData((UntrustedSpelling)99)]
    public void DescribeUntrustedSpelling_RefusesNoneAndAValueOutsideTheEnum(UntrustedSpelling reason) =>
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => PathHelper.DescribeUntrustedSpelling(reason));

    [Theory]
    [InlineData("/a/b\\c", "/a/b/c")]
    [InlineData("/a\\b/c", "/a/b/c")]
    [InlineData("/a/b/c\\", "/a/b/c")]
    public void OnUnix_ABackslashIsNeverFoldedSoPathsEqualIsFalse(string spelled, string slashed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.False(PathHelper.PathsEqual(spelled, slashed));
        Assert.False(PathHelper.PathsEqual(slashed, spelled));
        Assert.True(PathHelper.PathsEqual(spelled, spelled));
    }

    [Theory]
    [InlineData("/r/x\\y", "/r/x")]
    [InlineData("/r/x\\", "/r/x")]
    public void OnUnix_ANameJoinedByABackslash_IsNotUnderTheDirectory(string path, string directory)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.False(PathHelper.IsUnder(path, directory));
        Assert.True(PathHelper.IsUnder("/r/x/y", directory));
    }

    [Theory]
    [InlineData(false, "/a/b\\c", "/a/b\\c")]
    [InlineData(true, "C:\\a\\b\\c", "C:/a/b/c")]
    public void NormalizeAbsolute_KeepsABackslashOnUnixAndFoldsItOnWindows(bool onWindows, string spelled, string expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() == onWindows, "the row is for the other platform");

        Assert.Equal(expected, PathHelper.NormalizeAbsolute(spelled));
    }

    [Fact]
    public void OnWindows_PathsEqualAndIsUnderFoldTheBackslash()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "a backslash is an ordinary name character on Unix");

        Assert.True(PathHelper.PathsEqual("C:\\a\\b", "C:/a/b"));
        Assert.True(PathHelper.IsUnder("C:\\r\\x\\y", "C:/r/x"));
    }
}
