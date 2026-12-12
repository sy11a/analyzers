using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class MutationPathsTests
{
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Files(params string[] paths)
        => paths.ToDictionary(p => p, _ => (IReadOnlyList<string>)[], StringComparer.Ordinal);

    private static void AssertSame(IEnumerable<string> expected, IEnumerable<string> actual)
        => Assert.Equal(expected, actual, StringComparer.Ordinal);

    [Fact]
    public void Group_PutsAFileUnderTheDeepestContainingProject()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> grouped = MutationPaths.GroupChangedFilesByDeepestDirectory(
            Files("src/Lib/A.cs", "src/Lib/Sub/B.cs", "src/Lib/Sub/Deep/C.cs"),
            ["src/Lib", "src/Lib/Sub"]);

        AssertSame(["src/Lib", "src/Lib/Sub"], grouped.Keys);
        AssertSame(["src/Lib/A.cs"], grouped["src/Lib"]);
        AssertSame(["src/Lib/Sub/B.cs", "src/Lib/Sub/Deep/C.cs"], grouped["src/Lib/Sub"]);
    }

    [Fact]
    public void Group_DropsFilesOutsideEveryProject()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> grouped = MutationPaths.GroupChangedFilesByDeepestDirectory(
            Files("src/Lib/A.cs", "tools/x.cs", "src/Lib2/B.cs", "Lib/C.cs"),
            ["src/Lib"]);

        KeyValuePair<string, IReadOnlyList<string>> only = Assert.Single(grouped);
        Assert.Equal("src/Lib", only.Key);
        AssertSame(["src/Lib/A.cs"], only.Value);
    }

    [Fact]
    public void Group_ARootProject_OwnsEverythingNotUnderADeeperOne()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> grouped = MutationPaths.GroupChangedFilesByDeepestDirectory(
            Files("Top.cs", "src/Lib/A.cs"),
            [string.Empty, "src/Lib"]);

        AssertSame(["Top.cs"], grouped[string.Empty]);
        AssertSame(["src/Lib/A.cs"], grouped["src/Lib"]);
    }

    [Fact]
    public void Group_SortsDirectoriesAndFilesOrdinally()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> grouped = MutationPaths.GroupChangedFilesByDeepestDirectory(
            Files("src/Z/b.cs", "src/A/z.cs", "src/A/B.cs", "src/A/a.cs"),
            ["src/Z", "src/A"]);

        AssertSame(["src/A", "src/Z"], grouped.Keys);
        AssertSame(["src/A/B.cs", "src/A/a.cs", "src/A/z.cs"], grouped["src/A"]);
    }

    [Fact]
    public void Group_OnlyForwardSlashesAreSeparators()
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> grouped = MutationPaths.GroupChangedFilesByDeepestDirectory(
            Files(@"src\Lib\A.cs", "src/Lib/B.cs"),
            ["src/Lib"]);

        AssertSame(["src/Lib/B.cs"], grouped["src/Lib"]);
    }

    [Fact]
    public void Group_NoFilesOrNoProjects_IsEmpty()
    {
        Assert.Empty(MutationPaths.GroupChangedFilesByDeepestDirectory(Files(), ["src/Lib"]));
        Assert.Empty(MutationPaths.GroupChangedFilesByDeepestDirectory(Files("src/Lib/A.cs"), []));
    }
}
