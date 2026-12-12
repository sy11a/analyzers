using System.Globalization;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class UntestedInputsReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // One row per run dir. The files: `<file name>\n<content>` blocks joined by "\n--\n". The expected map: one line per
    // project in ordinal order, `<project> <ownCompile> <reference>...` (references in ordinal order), joined by "\n".
    public static TheoryData<string, string> Cases
    {
        get
        {
            return new()
            {
                // The project, the own-compile count and the references.
                { "a.untested.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=3\n/repo/src/A/A.csproj\n/repo/src/B/B.csproj\n", "/repo/src/A.Tests/A.Tests.csproj 3 /repo/src/A/A.csproj /repo/src/B/B.csproj" },
                // No references: an empty reference set.
                { "a.untested.txt\n/repo/src/A/A.csproj\nownCompile=0", "/repo/src/A/A.csproj 0" },
                // Two evaluations of one project: the max count and the union of references, in either order.
                { "a.untested.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=2\n/repo/src/A/A.csproj\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=5\n/repo/src/B/B.csproj\n/repo/src/C/C.csproj", "/repo/src/A.Tests/A.Tests.csproj 5 /repo/src/A/A.csproj /repo/src/B/B.csproj /repo/src/C/C.csproj" },
                { "a.untested.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=5\n/repo/src/A/A.csproj\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=2\n/repo/src/B/B.csproj\n/repo/src/C/C.csproj", "/repo/src/A.Tests/A.Tests.csproj 5 /repo/src/A/A.csproj /repo/src/B/B.csproj /repo/src/C/C.csproj" },
                // One file per project: one entry per project.
                { "a.untested.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=1\n/repo/src/A/A.csproj\n--\nb.untested.txt\n/repo/src/A/A.csproj\nownCompile=4", "/repo/src/A.Tests/A.Tests.csproj 1 /repo/src/A/A.csproj\n/repo/src/A/A.csproj 4" },
                // A malformed second evaluation keeps the good one.
                { "a.untested.txt\n/repo/src/A/A.csproj\nownCompile=2\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/A/A.csproj\nownCompile=x\n/repo/src/C/C.csproj", "/repo/src/A/A.csproj 2 /repo/src/B/B.csproj" },
                // Anything but `ownCompile=` and a non-negative int on line 2 skips the file; the next file still counts.
                { "a.untested.txt\n/repo/src/A/A.csproj\nownCompile=\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                { "a.untested.txt\n/repo/src/A/A.csproj\nownCompile=-1\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                { "a.untested.txt\n/repo/src/A/A.csproj\nownCompile=two\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                { "a.untested.txt\n/repo/src/A/A.csproj\nowncompile=2\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                { "a.untested.txt\n/repo/src/A/A.csproj\n2\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                { "a.untested.txt\n/repo/src/A/A.csproj\n ownCompile=2\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                { "a.untested.txt\n/repo/src/A/A.csproj\nownCompile=+2\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                { "a.untested.txt\n/repo/src/A/A.csproj\nownCompile=99999999999\n/repo/src/B/B.csproj\n--\nb.untested.txt\n/repo/src/C/C.csproj\nownCompile=1", "/repo/src/C/C.csproj 1" },
                // Fewer than two lines (empty, one line, one line and a newline) and a blank first line: skipped.
                { "a.untested.txt\n", string.Empty },
                { "a.untested.txt\n/repo/src/A/A.csproj", string.Empty },
                { "a.untested.txt\n/repo/src/A/A.csproj\n", string.Empty },
                { "a.untested.txt\n   \nownCompile=1\n/repo/src/A/A.csproj", string.Empty },
                // Dot-dot segments, surrounding whitespace and blank reference lines are normalised.
                { "a.untested.txt\n  /repo/src/A.Tests/A.Tests.csproj \nownCompile=1\n/repo/src/Other/../A/A.csproj\n\n   \n\t/repo/src/B/B.csproj", "/repo/src/A.Tests/A.Tests.csproj 1 /repo/src/A/A.csproj /repo/src/B/B.csproj" },
                // Only `*.untested.txt` files are read.
                { "a.ref.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=1\n/repo/src/A/A.csproj\n--\na.asmref.txt\n/repo/src/A.Tests/A.Tests.csproj\nownCompile=1\n/repo/src/A/A.csproj\n--\na.test.txt\nproject=/repo/src/A.Tests/A.Tests.csproj\nownCompile=1\n--\nb.untested.txt\n/repo/src/B/B.csproj\nownCompile=1", "/repo/src/B/B.csproj 1" },
            };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Read_GivesOneEntryPerProject(string files, string expected)
    {
        foreach (string block in files.Split("\n--\n"))
        {
            int newline = block.IndexOf('\n', StringComparison.Ordinal);
            _ = _temp.WriteFile(block[..newline], block[(newline + 1)..]);
        }

        Assert.Equal(expected, Render(UntestedInputsReader.Read(_temp.Path)));
    }

    [Fact]
    public void Read_MissingRunDirectory_GivesAnEmptyMap()
        => Assert.Empty(UntestedInputsReader.Read(_temp.Combine("missing")));

    [Fact]
    public void Read_RelativePath_IsMadeFull()
    {
        _ = _temp.WriteFile("a.untested.txt", "src/A/A.csproj\nownCompile=1\nsrc/B/B.csproj");

        IReadOnlyDictionary<string, UntestedInputs> map = UntestedInputsReader.Read(_temp.Path);

        Assert.True(Path.IsPathFullyQualified(Assert.Single(map).Key));
        Assert.Equal($"{Path.GetFullPath("src/A/A.csproj").Replace('\\', '/')} 1 {Path.GetFullPath("src/B/B.csproj").Replace('\\', '/')}", Render(map));
    }

    [Fact]
    public void Read_BackslashesOnWindows_AreFoldedIntoForwardSlashes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "a backslash is an ordinary file-name character off Windows");
        _ = _temp.WriteFile("a.untested.txt", "  /repo/src\\A.Tests\\A.Tests.csproj \nownCompile=1\n\t/repo\\src\\B\\B.csproj");

        Assert.Equal("/repo/src/A.Tests/A.Tests.csproj 1 /repo/src/B/B.csproj", Render(UntestedInputsReader.Read(_temp.Path)));
    }

    [Fact]
    public void Read_BackslashesOffWindows_AreKeptVerbatim()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        _ = _temp.WriteFile("a.untested.txt", "  /repo/src\\A.Tests\\A.Tests.csproj \nownCompile=1\n\t/repo\\src\\B\\B.csproj");

        Assert.Equal("/repo/src\\A.Tests\\A.Tests.csproj 1 /repo\\src\\B\\B.csproj", Render(UntestedInputsReader.Read(_temp.Path)));
    }

    [Fact]
    public void Read_RelativePathWithBackslashesOffWindows_KeepsThemInTheFullPath()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        _ = _temp.WriteFile("a.untested.txt", "src/A/A.csproj\nownCompile=1\nsrc\\B\\B.csproj");

        IReadOnlyDictionary<string, UntestedInputs> map = UntestedInputsReader.Read(_temp.Path);

        string expectedB = Path.Combine(Directory.GetCurrentDirectory(), "src\\B\\B.csproj");
        Assert.Equal($"{Path.GetFullPath("src/A/A.csproj")} 1 {expectedB}", Render(map));
    }

    private static string Render(IReadOnlyDictionary<string, UntestedInputs> map)
    {
        IEnumerable<string> lines = map.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => string.Join(
            ' ',
            [e.Key, e.Value.OwnCompileCount.ToString(CultureInfo.InvariantCulture), .. e.Value.CountedReferences.Order(StringComparer.Ordinal)]));
        return string.Join('\n', lines);
    }
}
