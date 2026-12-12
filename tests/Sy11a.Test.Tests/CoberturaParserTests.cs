using System.Globalization;
using System.Xml;

namespace Sy11a.Test.Tests;

public sealed class CoberturaParserTests
{
    private const string Root = "/repo";

    private static string Class(string filename, (int Line, string Hits)[] lines, (int Line, string Hits)[]? methodLines = null)
    {
        string methods = methodLines is null
            ? string.Empty
            : $"""<methods><method name="M" signature="()" line-rate="1"><lines>{LineElements(methodLines)}</lines></method></methods>""";
        return $"""<class name="C" filename="{filename}" line-rate="1">{methods}<lines>{LineElements(lines)}</lines></class>""";
    }

    private static string LineElements((int Line, string Hits)[] lines)
    {
        return string.Concat(lines.Select(static l => string.Create(
            CultureInfo.InvariantCulture, $"""<line number="{l.Line}" hits="{l.Hits}" branch="False" />""")));
    }

    private static string Report(string[] sources, params string[] classes)
    {
        string sourceElements = string.Concat(sources.Select(static s => $"<source>{s}</source>"));
        return $"""<coverage line-rate="0.5"><sources>{sourceElements}</sources><packages><package name="P"><classes>{string.Concat(classes)}</classes></package></packages></coverage>""";
    }

    private static FileCoverage Parse(string xml, Func<string, bool>? fileExists = null)
        => CoberturaParser.Parse(xml, Root, fileExists ?? (static _ => true));

    [Fact]
    public void SingleSource_GivesRepositoryRelativePathAndLinesWithHits()
    {
        string xml = Report(["/repo/src/"], Class("Lib/A.cs", [(10, "0"), (11, "3")]));

        FileCoverage coverage = Parse(xml);

        KeyValuePair<string, IReadOnlyDictionary<int, int>> file = Assert.Single(coverage.Files);
        Assert.Equal("src/Lib/A.cs", file.Key);
        Assert.Equal(2, file.Value.Count);
        Assert.Equal(0, file.Value[10]);
        Assert.Equal(3, file.Value[11]);
    }

    [Fact]
    public void MethodLines_AreNotRead()
    {
        string xml = Report(["/repo/src/"], Class("Lib/A.cs", [(10, "1")], [(10, "1"), (99, "1")]));

        FileCoverage coverage = Parse(xml);

        IReadOnlyDictionary<int, int> lines = coverage.Files["src/Lib/A.cs"];
        _ = Assert.Single(lines);
        Assert.False(lines.ContainsKey(99));
    }

    [Fact]
    public void FileInTwoClasses_IsMergedKeepingTheLargerHitCount()
    {
        string xml = Report(
            ["/repo/src/"],
            Class("Lib/A.cs", [(1, "0"), (2, "5")]),
            Class("Lib/A.cs", [(1, "2"), (2, "1"), (3, "0")]));

        FileCoverage coverage = Parse(xml);

        IReadOnlyDictionary<int, int> lines = coverage.Files["src/Lib/A.cs"];
        Assert.Equal(3, lines.Count);
        Assert.Equal(2, lines[1]);
        Assert.Equal(5, lines[2]);
        Assert.Equal(0, lines[3]);
    }

    [Fact]
    public void LineSeenTwiceInOneClass_KeepsTheLargerHitCount()
    {
        string xml = Report(["/repo/src/"], Class("Lib/A.cs", [(1, "4"), (1, "2")]));

        FileCoverage coverage = Parse(xml);

        Assert.Equal(4, coverage.Files["src/Lib/A.cs"][1]);
    }

    [Fact]
    public void SlashSource_ResolvesFilenameWithoutLeadingSlashToTheAbsolutePath()
    {
        string xml = Report(["/"], Class("repo/src/Lib/A.cs", [(1, "1")]));

        FileCoverage coverage = Parse(xml);

        Assert.Contains("src/Lib/A.cs", coverage.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void RootedFilename_IsUsedAsIs()
    {
        string xml = Report(["/elsewhere/"], Class("/repo/src/Lib/A.cs", [(1, "1")]));

        FileCoverage coverage = Parse(xml);

        Assert.Contains("src/Lib/A.cs", coverage.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void SeveralSources_FirstExistingCandidateWins()
    {
        string xml = Report(["/repo/src/", "/repo/lib/", "/repo/tools/"], Class("A.cs", [(1, "1")]));

        FileCoverage coverage = Parse(xml, static path => path is "/repo/lib/A.cs" or "/repo/tools/A.cs");

        Assert.Equal(["lib/A.cs"], coverage.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void SeveralSources_NoneExisting_DropsTheFile()
    {
        string xml = Report(["/repo/src/", "/repo/lib/"], Class("A.cs", [(1, "1")]));

        FileCoverage coverage = Parse(xml, static _ => false);

        Assert.Empty(coverage.Files);
    }

    [Fact]
    public void SingleSource_NeverAsksIfTheFileExists()
    {
        string xml = Report(["/repo/src/"], Class("Lib/A.cs", [(1, "1")]));

        FileCoverage coverage = Parse(xml, static _ => throw new InvalidOperationException("fileExists must not be called"));

        Assert.Contains("src/Lib/A.cs", coverage.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void PathOutsideTheRepository_IsDropped()
    {
        string xml = Report(
            ["/"],
            Class("_/src/Humanizer/Humanizer.cs", [(1, "1")]),
            Class("/repo2/src/B.cs", [(1, "1")]),
            Class("repo/src/Lib/A.cs", [(1, "1")]));

        FileCoverage coverage = Parse(xml);

        Assert.Equal(["src/Lib/A.cs"], coverage.Files.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void EmptyReport_GivesEmptyCoverage()
    {
        FileCoverage coverage = Parse("""<coverage line-rate="0"><sources /><packages /></coverage>""");

        Assert.Empty(coverage.Files);
    }

    [Theory]
    [InlineData("3000000000", int.MaxValue)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("-5", 0)]
    [InlineData("abc", 0)]
    [InlineData("", 0)]
    public void Hits_AreClampedOrZero(string hits, int expected)
    {
        string xml = Report(["/repo/src/"], Class("Lib/A.cs", [(1, hits)]));

        FileCoverage coverage = Parse(xml);

        Assert.Equal(expected, coverage.Files["src/Lib/A.cs"][1]);
    }

    [Fact]
    public void MalformedXml_ThrowsXmlException()
        => _ = Assert.Throws<XmlException>(() => Parse("<coverage><sources>"));
}
