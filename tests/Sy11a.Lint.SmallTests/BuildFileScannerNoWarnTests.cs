using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Where <see cref="BuildFileScanner.ScanNoWarn"/> places a SY-NOWARN finding for a gated id the project's NoWarn or
/// WarningsNotAsErrors lists: at the id on a build-file line, at the open tag of an element whose value lists an id
/// markup splits, or at the project file when no build file holds the id. The build files are written to a temporary
/// repository because <see cref="BypassFileCache.GetBuildFiles"/> lists them by walking the repository root.
/// </summary>
public sealed class BuildFileScannerNoWarnTests : IDisposable
{
    private const string Props = "Directory.Build.props";
    private const string UnknownNoWarn = "    <NoWarn>$(NoWarn);<!--y--> <!--z--></NoWarn>";
    private const string Catalog = """
        {"rules":[
          {"id":"CA1031","title":"T","decision":{"severity":"error"}},
          {"id":"CA2007","title":"T","decision":{"severity":"error"}},
          {"id":"CS1591","title":"T","decision":{"severity":"warning"}}
        ]}
        """;

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    // A props file whose property group holds the given lines (line 3 on).
    private void WriteProps(string relative, params string[] lines) =>
        _ = _repo.WriteFile(relative, string.Join('\n', ["<Project>", "  <PropertyGroup>", .. lines, "  </PropertyGroup>", "</Project>"]));

    private List<(string RuleId, string Message, string Path, int Line, int Column)> Scan(
        string[] noWarn, string[]? warningsNotAsErrors = null)
    {
        CompiledProject project = new("App", "net10.0", "app.sarif", _repo.Combine("App.csproj"))
        {
            NoWarn = noWarn,
            WarningsNotAsErrors = warningsNotAsErrors ?? [],
        };
        BypassFileCache cache = new(_repo.Path, TrackedFiles.Unavailable, selfPolicy: false);
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups = [];

        BuildFileScanner.ScanNoWarn(_repo.Path, project, RuleCatalog.Parse(Catalog), cache, groups);

        return [.. groups.Values
            .Select(a => (a.RuleId, a.Message, a.Path, a.StartLine, a.StartColumn))
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .ThenBy(f => f.StartLine)
            .ThenBy(f => f.StartColumn)
            .ThenBy(f => f.Message, StringComparer.Ordinal),];
    }

    private static int ColumnOf(string line, string text) => line.IndexOf(text, StringComparison.Ordinal) + 1;

    // The early return: neither list holds a gated id (a warning-only id, an id the catalog does not know, an empty
    // entry), so no build file is read and nothing is reported, the line that spells the ids included.
    [Fact]
    public void NoGatedIdInEitherList_IsNoFinding()
    {
        WriteProps(Props, "    <NoWarn>CS1591;IDE0005</NoWarn>", "    <WarningsNotAsErrors>CS1591</WarningsNotAsErrors>");

        Assert.Empty(Scan(["CS1591", "IDE0005", " "], ["CS1591"]));
    }

    [Fact]
    public void AGatedIdOnANoWarnLine_IsReportedAtTheId()
    {
        const string line = "    <NoWarn>$(NoWarn);CA1031</NoWarn>";
        WriteProps(Props, line);

        Assert.Equal([("SY-NOWARN", "CA1031 is listed in NoWarn", Props, 3, ColumnOf(line, "CA1031"))], Scan(["CA1031"]));
    }

    [Fact]
    public void AGatedIdOnAWarningsNotAsErrorsLine_IsReportedAtTheId()
    {
        const string line = "    <WarningsNotAsErrors>CS1591,ca2007</WarningsNotAsErrors>";
        WriteProps(Props, line);

        Assert.Equal(
            [("SY-NOWARN", "CA2007 is listed in WarningsNotAsErrors", Props, 3, ColumnOf(line, "ca2007"))],
            Scan([], ["CS1591, ca2007"]));
    }

    // The continue paths: a build file without the element, and the element's lines the id is not on.
    [Fact]
    public void AFileWithoutTheElement_AndElementLinesWithoutTheId_AreSkipped()
    {
        WriteProps("src/Other.props", "    <Nullable>enable</Nullable>");
        WriteProps(Props, "    <NoWarn>", "      $(NoWarn);", "      CA1031", "    </NoWarn>");

        Assert.Equal([("SY-NOWARN", "CA1031 is listed in NoWarn", Props, 5, 7)], Scan(["CA1031"]));
    }

    // The line search cannot place an id a comment splits; the element's value lists it, so it is placed at the open
    // tag.
    [Fact]
    public void AnIdSplitByMarkup_IsReportedAtTheElementsOpenTag()
    {
        WriteProps(Props, "    <Nullable>enable</Nullable>", "    <NoWarn>CA10<!--x-->31</NoWarn>");

        Assert.Equal([("SY-NOWARN", "CA1031 is listed in NoWarn", Props, 4, 5)], Scan(["CA1031"]));
    }

    // No build file holds the id and every element's value is known: the finding falls back to the project file.
    [Fact]
    public void AnIdNoBuildFileHolds_IsReportedAtTheProjectFile()
    {
        WriteProps(Props, "    <NoWarn>CA1031</NoWarn>");

        Assert.Equal(
            [("SY-NOWARN", "CA2007 is listed in NoWarn" + BypassScanner.SetOutsideRepoSuffix, "App.csproj", 1, 1)],
            Scan(["CA2007"]));
    }

    [Fact]
    public void AnIdNoBuildFileHolds_WithNoBuildFileAtAll_IsReportedAtTheProjectFile()
    {
        Assert.Equal(
            [("SY-NOWARN", "CA1031 is listed in WarningsNotAsErrors" + BypassScanner.SetOutsideRepoSuffix, "App.csproj", 1, 1)],
            Scan([], ["CA1031"]));
    }

    // Two ids: the one on a line is placed there, the other falls back to the project file; both lists are scanned.
    [Fact]
    public void TwoIds_OneOnALine_AndOneNowhere_EachIsReportedWhereItIs()
    {
        const string line = "    <NoWarn>CA1031;CS1591</NoWarn>";
        WriteProps(Props, line, "    <WarningsNotAsErrors>CA2007</WarningsNotAsErrors>");

        Assert.Equal(
            [
                ("SY-NOWARN", "CA2007 is listed in NoWarn" + BypassScanner.SetOutsideRepoSuffix, "App.csproj", 1, 1),
                ("SY-NOWARN", "CA1031 is listed in NoWarn", Props, 3, ColumnOf(line, "CA1031")),
                ("SY-NOWARN", "CA2007 is listed in WarningsNotAsErrors", Props, 4, ColumnOf("    <WarningsNotAsErrors>CA2007", "CA2007")),
            ],
            Scan(["CA1031", "CA2007", "CS1591"], ["CA2007"]));
    }

    // A props file of xml:space="preserve" (#1246): the whitespace-only node between the comments leaves the value of
    // each element unknown, so each element may list any gated id.
    private void WriteUnknownProps(string relative, params string[] lines) =>
        _ = _repo.WriteFile(relative, string.Join('\n', ["<Project xml:space=\"preserve\">", "  <PropertyGroup>", .. lines, "  </PropertyGroup>", "</Project>"]));

    // #1283: an id an element of known value lists is placed there, and an element of unknown value in another file may
    // define it too, so it is placed at that element's open tag as well; the id is set in the repository, no fallback.
    [Fact]
    public void AnIdAKnownElementLists_IsAlsoReportedAtAnElementOfUnknownValue()
    {
        WriteProps(Props, "    <NoWarn>CA10<!--x-->31</NoWarn>");
        WriteUnknownProps("src/Other.props", UnknownNoWarn);

        Assert.Equal(
            [
                ("SY-NOWARN", "CA1031 is listed in NoWarn", Props, 3, 5),
                ("SY-NOWARN", "CA1031 is listed in NoWarn", "src/Other.props", 3, 5),
            ],
            Scan(["CA1031"]));
    }

    // #1283: the same for an id the line search places; it is reported at the id and at the element of unknown value.
    [Fact]
    public void AnIdOnANoWarnLine_IsAlsoReportedAtAnElementOfUnknownValue()
    {
        const string line = "    <WarningsNotAsErrors>CA2007</WarningsNotAsErrors>";
        WriteProps(Props, line);
        WriteUnknownProps("src/Other.props", "    <WarningsNotAsErrors>$(WarningsNotAsErrors);<!--y--> <!--z--></WarningsNotAsErrors>");

        Assert.Equal(
            [
                ("SY-NOWARN", "CA2007 is listed in WarningsNotAsErrors", Props, 3, ColumnOf(line, "CA2007")),
                ("SY-NOWARN", "CA2007 is listed in WarningsNotAsErrors", "src/Other.props", 3, 5),
            ],
            Scan([], ["CA2007"]));
    }

    // #1283: an element of unknown value that spans lines places an id its lines hold at the id, and every other gated
    // id at its open tag. Only the id on the line is known to be set in the file: the other is set outside as well.
    [Fact]
    public void AnElementOfUnknownValueOverTheLines_PlacesTheIdItHoldsAtTheId_AndTheOtherAtItsOpenTag()
    {
        WriteUnknownProps(Props, "    <NoWarn>$(NoWarn);<!--y--> <!--z-->", "      CA1031</NoWarn>");

        Assert.Equal(
            [
                ("SY-NOWARN", "CA2007 is listed in NoWarn" + BypassScanner.SetOutsideRepoSuffix, "App.csproj", 1, 1),
                ("SY-NOWARN", "CA2007 is listed in NoWarn", Props, 3, 5),
                ("SY-NOWARN", "CA1031 is listed in NoWarn", Props, 4, 7),
            ],
            Scan(["CA1031", "CA2007"]));
    }

    // #1283: an id that only elements of unknown value may list is placed at each of them and, since none is known to
    // set it, at the project file with the set-outside suffix.
    [Fact]
    public void AnIdOnlyElementsOfUnknownValueMayList_IsAlsoReportedAsSetOutside()
    {
        WriteUnknownProps(Props, UnknownNoWarn);
        WriteUnknownProps("src/Other.props", UnknownNoWarn);

        Assert.Equal(
            [
                ("SY-NOWARN", "CA1031 is listed in NoWarn" + BypassScanner.SetOutsideRepoSuffix, "App.csproj", 1, 1),
                ("SY-NOWARN", "CA1031 is listed in NoWarn", Props, 3, 5),
                ("SY-NOWARN", "CA1031 is listed in NoWarn", "src/Other.props", 3, 5),
            ],
            Scan(["CA1031"]));
    }

    // Pin (#1283): the set-outside suffix is the project-file fallback's only; a finding in a build file never has it.
    [Fact]
    public void TheSetOutsideSuffix_IsOnTheProjectFileFindingOnly()
    {
        WriteProps(Props, "    <NoWarn>CA1031</NoWarn>");

        List<(string RuleId, string Message, string Path, int Line, int Column)> findings = Scan(["CA1031", "CA2007"]);

        Assert.NotEmpty(findings);
        Assert.All(findings, f => Assert.Equal(
            string.Equals(f.Path, "App.csproj", StringComparison.Ordinal),
            f.Message.EndsWith(BypassScanner.SetOutsideRepoSuffix, StringComparison.Ordinal)));
        Assert.Equal(2, findings.Count);
    }
}
