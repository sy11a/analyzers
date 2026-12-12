using Sy11a.Docs.Cli;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The path of the SARIF file (case 0009 R-002): the default lies under the root of the repository, a relative path is relative to the root.
/// </summary>
public sealed class DocsReportPathTests
{
    private static readonly string _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "docs-report-root"));

    [Theory]
    [InlineData(null, "artifacts/sy11a-docs/check.sarif")]
    [InlineData("check.sarif", "check.sarif")]
    [InlineData("reports/docs.sarif", "reports/docs.sarif")]
    [InlineData("./reports/../docs.sarif", "docs.sarif")]
    public void ResolveOutputPath_IsUnderTheRootForNoneOrARelativePath(string? output, string expectedRelative)
    {
        string expected = Path.GetFullPath(Path.Combine(_root, expectedRelative));

        Assert.Equal(expected, DocsReportWriter.ResolveOutputPath(output, _root));
    }

    [Fact]
    public void ResolveOutputPath_AnAbsolutePathIsKeptAndNormalised()
    {
        string absolute = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "elsewhere", "docs.sarif"));

        Assert.Equal(absolute, DocsReportWriter.ResolveOutputPath(absolute, _root));
        Assert.Equal(absolute, DocsReportWriter.ResolveOutputPath(Path.Combine(Path.GetTempPath(), "elsewhere", "x", "..", "docs.sarif"), _root));
    }

    [Fact]
    public void ResolveOutputPath_ARootIsRequired()
        => Assert.Throws<ArgumentNullException>(() => DocsReportWriter.ResolveOutputPath(output: null, repositoryRoot: null!));
}
