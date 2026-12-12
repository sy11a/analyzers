using System.Globalization;
using System.Runtime.Versioning;

namespace Sy11a.Gate.Tests;

/// <summary>
/// <see cref="PathHelper.ResolveFinal"/> (#815): the walk goes one link hop at a time, applies <c>..</c> to the resolved
/// prefix the way the kernel does, and answers null for a path it cannot resolve (a cycle, more than 40 hops, a link
/// whose read throws). Every test builds its links under the resolved temp root, so that a link in the temp path itself
/// cannot change an expectation.
/// </summary>
public sealed class PathHelperResolveFinalTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    // The temp root as ResolveFinal spells it: the base of every expectation.
    private string Root => Assert.IsType<string>(PathHelper.ResolveFinal(_temp.Path));

    public void Dispose() => _temp.Dispose();

    private static void SkipWithoutSymlinks() => Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private string Dir(string relative)
    {
        string full = $"{Root}/{relative}";
        _ = Directory.CreateDirectory(full);
        return full;
    }

    private string Link(string relative, string target)
    {
        string full = $"{Root}/{relative}";
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _ = Directory.CreateSymbolicLink(full, target);
        return full;
    }

    [Fact]
    public void ResolveFinal_ALinkInTheMiddleOfThePath_IsReplacedByItsTarget()
    {
        SkipWithoutSymlinks();
        string real = Dir("real/dir");
        string link = Link("link", real);

        Assert.Equal($"{real}/file.txt", PathHelper.ResolveFinal($"{link}/file.txt"));
    }

    [Fact]
    public void ResolveFinal_AChainedLink_ResolvesThroughTheLinkInItsTarget()
    {
        SkipWithoutSymlinks();
        string realRepository = Dir("real-a/repo");
        string a = Link("a", $"{Root}/real-a");
        string workspace = Link("ws", $"{a}/repo");

        Assert.Equal(realRepository, PathHelper.ResolveFinal(workspace));
        Assert.Equal($"{realRepository}/child", PathHelper.ResolveFinal($"{workspace}/child"));
    }

    [Fact]
    public void ResolveFinal_ARelativeTargetWithDotDotThroughALinkedDirectory_TakesTheDotDotFromTheResolvedPrefix()
    {
        SkipWithoutSymlinks();
        string expected = Dir("elsewhere/x");
        _ = Dir("elsewhere/deep");
        _ = Dir("r");
        _ = Link("r/sub", $"{Root}/elsewhere/deep");
        string link = Link("r/l", "sub/../x");

        string? resolved = PathHelper.ResolveFinal(link);

        Assert.Equal(expected, resolved);
        Assert.NotEqual($"{Root}/r/x", resolved, StringComparer.Ordinal);
    }

    [Fact]
    public void ResolveFinal_ARelativeTarget_IsTakenFromTheDirectoryOfTheLink()
    {
        SkipWithoutSymlinks();
        string target = Dir("p/target");
        string link = Link("p/l", "target");

        Assert.Equal(target, PathHelper.ResolveFinal(link));
    }

    [Fact]
    public void ResolveFinal_ALinkCycle_IsNull()
    {
        SkipWithoutSymlinks();
        string a = Link("a", $"{Root}/b");
        _ = Link("b", a);

        Assert.Null(PathHelper.ResolveFinal(a));
        Assert.Null(PathHelper.ResolveFinal($"{a}/x/y"));
    }

    [Fact]
    public void ResolveFinal_ALinkPointingAtItself_IsNull()
    {
        SkipWithoutSymlinks();
        string self = Link("self", $"{Root}/self");

        Assert.Null(PathHelper.ResolveFinal(self));
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public void ResolveFinal_AChainOfLinks_IsResolvedUpToFortyHops(int hops, bool resolves)
    {
        SkipWithoutSymlinks();
        string real = Dir("real");
        for (int i = hops; i >= 1; i--)
        {
            _ = Link(Invariant($"l{i}"), i == hops ? real : Invariant($"{Root}/l{i + 1}"));
        }

        string? resolved = PathHelper.ResolveFinal($"{Root}/l1");

        Assert.Equal(resolves ? real : null, resolved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveFinal_ADanglingLink_IsItsTargetAsWritten(bool relative)
    {
        SkipWithoutSymlinks();
        string link = Link("d/l", relative ? "gone" : $"{Root}/missing");

        Assert.Equal(relative ? $"{Root}/d/gone" : $"{Root}/missing", PathHelper.ResolveFinal(link));
    }

    [Fact]
    public void ResolveFinal_AMissingPathAndMissingAncestors_AreKeptAsSpelled()
    {
        string path = $"{Root}/no/such/ancestors/file.txt";

        Assert.Equal(path, PathHelper.ResolveFinal(path));
    }

    // On Unix a backslash is part of a name, not a separator: the kernel opens a file whose name holds the backslashes, so a
    // link target `..\..\x` must not climb to the real x two levels up.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ResolveFinal_ABackslashInALinkTarget_IsPartOfTheNameOnUnix()
    {
        SkipWithoutSymlinks();
        string real = Dir("x");
        string link = Link("d1/d2/link", "..\\..\\x");

        string? resolved = PathHelper.ResolveFinal(link);

        Assert.Equal($"{Root}/d1/d2/..\\..\\x", resolved);
        Assert.NotEqual(real, resolved, StringComparer.Ordinal);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ResolveFinal_ABackslashInTheInputPath_StaysInTheNameOnUnix()
    {
        SkipWithoutSymlinks();
        string path = $"{Root}/a\\..\\b";

        Assert.Equal(path, PathHelper.ResolveFinal(path));
    }

    // A regular file used as a directory is a path that does not exist (ENOTDIR): kept as spelled, like a missing path.
    [Fact]
    public void ResolveFinal_AFileUsedAsADirectory_IsKeptAsSpelled()
    {
        string file = $"{Root}/plain.txt";
        File.WriteAllText(file, "x");
        string path = $"{file}/child/leaf";

        Assert.Equal(path, PathHelper.ResolveFinal(path));
    }

    // A segment longer than NAME_MAX makes the probe throw PathTooLongException: that is a name that does not exist, kept as
    // spelled like ENOENT, and a link in the prefix before it is still followed.
    [Theory]
    [InlineData(255, false)]
    [InlineData(256, false)]
    [InlineData(300, false)]
    [InlineData(100_000, false)]
    [InlineData(300, true)]
    public void ResolveFinal_ASegmentLongerThanNameMax_IsKeptAsSpelled(int length, bool throughLink)
    {
        if (throughLink)
        {
            SkipWithoutSymlinks();
        }

        string prefix = throughLink ? Link("link", Dir("real/dir")) : Dir("plain");
        string expectedPrefix = throughLink ? $"{Root}/real/dir" : prefix;
        string tail = $"{new string('a', length)}/more/file.txt";

        Assert.Equal($"{expectedPrefix}/{tail}", PathHelper.ResolveFinal($"{prefix}/{tail}"));
    }

    // A path over PATH_MAX made of short names that really exist is not "missing": the walk cannot resolve it, so it answers null.
    // No absolute path of that depth can be written, so the tree is built in chunks: chunk i is created through a short link to
    // the deepest directory of chunk i-1, and removed the same way, deepest chunk first.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ResolveFinal_APathOverPathMaxOfShortExistingSegments_IsNull()
    {
        SkipWithoutSymlinks();

        const int Chunks = 3;
        const int Depth = 300;
        string segments = string.Concat(Enumerable.Repeat("/d123", Depth));
        List<string> starts = [Dir("deep")];
        try
        {
            string deepest = starts[0];
            for (int i = 0; i < Chunks; i++)
            {
                _ = Directory.CreateDirectory(starts[i] + segments);
                deepest += segments;
                if (i < Chunks - 1)
                {
                    starts.Add(Link(Invariant($"hop{i}"), deepest));
                }
            }

            string path = starts[0] + string.Concat(Enumerable.Repeat(segments, Chunks));
            Assert.True(path.Length > 4096);

            Assert.Null(PathHelper.ResolveFinal(path));
        }
        finally
        {
            for (int i = starts.Count - 1; i >= 0; i--)
            {
                for (int level = Depth; level >= 1; level--)
                {
                    Directory.Delete(starts[i] + string.Concat(Enumerable.Repeat("/d123", level)));
                }

                if (i > 0)
                {
                    File.Delete(starts[i]);
                }
            }
        }
    }

    // A link under a directory the process may not search cannot be read: the walk answers null, never the spelling.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ResolveFinal_ALinkThatCannotBeRead_IsNull()
    {
        SkipWithoutSymlinks();
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process bypasses directory permissions, so access is never denied");

        string locked = Dir("locked");
        string link = Link("locked/link", $"{Root}/anywhere");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            Assert.Null(PathHelper.ResolveFinal(link));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void ResolveFinal_AnEmptyPath_IsEmpty() => Assert.Equal(string.Empty, PathHelper.ResolveFinal(string.Empty));
}
