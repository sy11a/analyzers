using System.Globalization;

namespace Sy11a.Test.Tests;

public sealed class CoberturaBranchTests
{
    private const string Root = "/repo";
    private const string Path = "src/A.cs";

    private static string Line(int number, string hits, string branch, string? condition)
    {
        string attribute = condition is null ? string.Empty : $""" condition-coverage="{condition}" """;
        return string.Create(CultureInfo.InvariantCulture, $"""<line number="{number}" hits="{hits}" branch="{branch}"{attribute}/>""");
    }

    private static string Report(params string[][] classes)
    {
        string body = string.Concat(classes.Select(static lines =>
            $"""<class name="C" filename="A.cs" line-rate="1"><lines>{string.Concat(lines)}</lines></class>"""));
        return $"""<coverage line-rate="0.5"><sources><source>/repo/src/</source></sources><packages><package name="P"><classes>{body}</classes></package></packages></coverage>""";
    }

    private static FileCoverage Parse(string xml) => CoberturaParser.Parse(xml, Root, static _ => true);

    [Theory]
    [InlineData("True")]
    [InlineData("true")]
    public void BranchTrueInEitherCase_GivesTheCount(string branch)
    {
        FileCoverage coverage = Parse(Report([Line(10, "1", branch, "50% (1/2)")]));

        BranchCount count = Assert.Single(coverage.Branches[Path]).Value;
        Assert.Equal(new BranchCount(1, 2), count);
    }

    [Theory]
    [InlineData("100% (3/2)")]
    [InlineData("0% (1/0)")]
    [InlineData("50%")]
    [InlineData("50% (a/b)")]
    [InlineData("50% (-1/2)")]
    [InlineData("50% 1/2)")]
    public void MalformedOrOutOfRangeCondition_IsIgnored(string condition)
    {
        FileCoverage coverage = Parse(Report([Line(10, "1", "True", condition)]));

        Assert.Empty(coverage.Branches[Path]);
        Assert.Equal(1, coverage.Files[Path][10]);
    }

    [Fact]
    public void BranchFalse_OrWithoutCondition_GivesNoBranch()
    {
        FileCoverage coverage = Parse(Report([Line(10, "1", "False", "50% (1/2)"), Line(11, "1", "True", condition: null)]));

        Assert.Empty(coverage.Branches[Path]);
    }

    [Fact]
    public void TwoEntriesForOneLine_KeepTheMaximumOfEachAxis()
    {
        FileCoverage coverage = Parse(Report(
            [Line(10, "1", "True", "50% (1/4)")],
            [Line(10, "1", "True", "50% (3/3)")]));

        Assert.Equal(new BranchCount(3, 4), coverage.Branches[Path][10]);
    }

    [Fact]
    public void FileCoverageMerge_MergesBranchesTheSameWay()
    {
        FileCoverage first = Parse(Report([Line(10, "1", "True", "50% (1/4)"), Line(11, "1", "True", "50% (1/2)")]));
        FileCoverage second = Parse(Report([Line(10, "1", "True", "50% (3/3)")]));

        FileCoverage merged = FileCoverage.Merge([first, second]);

        Assert.Equal(new BranchCount(3, 4), merged.Branches[Path][10]);
        Assert.Equal(new BranchCount(1, 2), merged.Branches[Path][11]);
    }

    [Fact]
    public void GermanCulture_GivesTheSameResult()
    {
        string xml = Report([Line(10, "1234", "True", "50% (1/2)")]);
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            FileCoverage coverage = Parse(xml);

            Assert.Equal(new BranchCount(1, 2), coverage.Branches[Path][10]);
            Assert.Equal(1234, coverage.Files[Path][10]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void LineCoverage_IsUnchangedByBranchData()
    {
        FileCoverage coverage = Parse(Report([Line(10, "0", "True", "0% (0/2)"), Line(11, "5", "False", condition: null), Line(12, "2", "True", "100% (2/2)")]));

        Assert.Equal(0, coverage.Files[Path][10]);
        Assert.Equal(5, coverage.Files[Path][11]);
        Assert.Equal(2, coverage.Files[Path][12]);
        Assert.Equal(3, coverage.Files[Path].Count);
        Assert.Equal(2, coverage.Branches[Path].Count);
    }
}
