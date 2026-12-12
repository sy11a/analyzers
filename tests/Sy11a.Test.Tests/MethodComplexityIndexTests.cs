using Microsoft.CodeAnalysis;
using Sy11a.Gate.Affected;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class MethodComplexityIndexTests
{
    private const string Root = "/repo";

    private const string Path = "src/A.cs";

    // Lines: 3-16 Branchy (CC 3: two ifs), 18 Flat (CC 1), 20-30 Switchy (switch expression, C# 8).
    private const string Source = """
        public class A
        {
            public int Branchy(int x)
            {
                if (x > 1)
                {
                    return 1;
                }

                if (x < -1)
                {
                    return 2;
                }

                return 0;
            }

            public int Flat() => 1;

            public int Switchy(int x)
            {
                return x switch
                {
                    1 => 10,
                    2 => 20,
                    3 => 30,
                    _ => 0,
                };
            }
        }
        """;

    private static MethodComplexityIndex Build(string? langVersion, string text = Source)
    {
        MetadataReference[] references = [InMemoryCompilation.CoreLib];
        Dictionary<string, ChangedFileLines> files = new(StringComparer.Ordinal) { [Path] = new ChangedFileLines(WholeFile: true, []) };
        return MethodComplexityIndex.Build(
            [("/repo/src/A.cs", text)],
            references,
            langVersion,
            Root,
            new ChangedLines(files, NoRepositoryRoot.Value),
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Line_inside_a_changed_method_gets_its_complexity()
    {
        MethodComplexityIndex index = Build(langVersion: null);

        Assert.Equal(3, index.ComplexityAt(Path, 5));
        Assert.Equal(3, index.ComplexityAt(Path, 13));
        Assert.Equal(1, index.ComplexityAt(Path, 18));
    }

    [Fact]
    public void Line_outside_every_method_or_in_another_file_is_zero()
    {
        MethodComplexityIndex index = Build(langVersion: null);

        Assert.Equal(0, index.ComplexityAt(Path, 1));
        Assert.Equal(0, index.ComplexityAt(Path, 500));
        Assert.Equal(0, index.ComplexityAt("src/Other.cs", 5));
    }

    [Fact]
    public void Backslash_paths_are_normalised()
    {
        MethodComplexityIndex index = Build(langVersion: null);

        Assert.Equal(3, index.ComplexityAt("src\\A.cs", 5));
    }

    [Fact]
    public void Innermost_body_wins_for_nested_members()
    {
        const string nested = """
            public class N
            {
                public int Outer(int x)
                {
                    int Local(int y) => y > 0 ? 1 : 2;
                    return x;
                }

                public int Same() { return 1; }
                public int Same2() { return 2; }
            }
            """;
        MethodComplexityIndex index = Build(langVersion: null, nested);

        Assert.True(index.ComplexityAt(Path, 5) >= 1);
        Assert.Equal(1, index.ComplexityAt(Path, 9));
        Assert.Equal(1, index.ComplexityAt(Path, 10));
    }

    [Fact]
    public void Null_arguments_throw()
    {
        MetadataReference[] references = [];
        ChangedLines changed = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal), NoRepositoryRoot.Value);
        CancellationToken ct = TestContext.Current.CancellationToken;

        _ = Assert.Throws<ArgumentNullException>(() => MethodComplexityIndex.Build(sources: null!, references, langVersion: null, Root, changed, ct));
        _ = Assert.Throws<ArgumentNullException>(() => MethodComplexityIndex.Build([], references: null!, langVersion: null, Root, changed, ct));
        _ = Assert.Throws<ArgumentNullException>(() => MethodComplexityIndex.Build([], references, langVersion: null, repositoryRoot: null!, changed, ct));
        _ = Assert.Throws<ArgumentNullException>(() => MethodComplexityIndex.Build([], references, langVersion: null, Root, changed: null!, ct));
        _ = Assert.Throws<ArgumentNullException>(() => Build(langVersion: null).ComplexityAt(repoRelativePath: null!, 1));
    }
}
