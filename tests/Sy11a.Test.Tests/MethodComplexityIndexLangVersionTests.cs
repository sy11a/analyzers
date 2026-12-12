using Microsoft.CodeAnalysis;
using Sy11a.Gate.Affected;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

// The `LangVersion` tests of MethodComplexityIndex.
public sealed class MethodComplexityIndexLangVersionTests
{
    // A record is only a type declaration from C# 9; before that the text parses as top-level statements,
    // so the complexity at M's line spans both M and N (3) instead of M alone (2).
    private const string Record = """
        public record R(int X)
        {
            public int M(int x)
            {
                if (x > 0) { return 1; }
                return 0;
            }

            public int N(int x)
            {
                if (x < 0) { return 2; }
                return 0;
            }
        }
        """;

    private static int ComplexityAt(string? langVersion)
    {
        MetadataReference[] references = [InMemoryCompilation.CoreLib];
        Dictionary<string, ChangedFileLines> files = new(StringComparer.Ordinal)
        {
            ["src/A.cs"] = new ChangedFileLines(WholeFile: true, []),
        };
        MethodComplexityIndex index = MethodComplexityIndex.Build(
            [("/repo/src/A.cs", Record)],
            references,
            langVersion,
            "/repo",
            new ChangedLines(files, NoRepositoryRoot.Value),
            TestContext.Current.CancellationToken);
        return index.ComplexityAt("src/A.cs", line: 5);
    }

    [Fact]
    public void Lang_version_is_honoured()
    {
        Assert.Equal(3, ComplexityAt("8.0"));
        Assert.Equal(2, ComplexityAt("9.0"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("not-a-version")]
    [InlineData("latest")]
    public void Missing_or_unparseable_lang_version_falls_back_to_latest(string? langVersion)
        => Assert.Equal(2, ComplexityAt(langVersion));
}
