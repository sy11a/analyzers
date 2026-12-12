using Sy11a.Gate;
using static Sy11a.Lint.Tests.TestRepo;

namespace Sy11a.Lint.SmallTests;

public sealed class NoWarnScannerTests : IDisposable
{
    private const string Outside = FindingFormat.OutsideSuffix;

    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf(("CA1031", "error"), ("CA1707", "error"), ("CA1861", "none")),
    };

    public void Dispose() => _repo.Dispose();

    private CheckReport Scan(string[] noWarn, string[]? notAsError = null, string? projectPath = null)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            NoWarn = noWarn,
            WarningsNotAsErrors = notAsError ?? p.WarningsNotAsErrors,
            ProjectPath = projectPath ?? _repo.FullPath("src/App/App.csproj"),
        });
        return _repo.Build();
    }

    [Fact]
    public void GatedNoWarnEntry_IsAFindingAtTheLineAndColumnOfTheId()
    {
        const string line = "    <NoWarn>$(NoWarn);CA1031</NoWarn>";
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(line));

        CheckReport report = Scan(["CA1031"]);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-NOWARN", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("CA1031 is listed in NoWarn", finding.Message);
        Assert.Equal("Directory.Build.props", finding.Path);
        Assert.Equal(3, finding.StartLine);
        Assert.Equal(line.IndexOf("CA1031", StringComparison.Ordinal) + 1, finding.StartColumn);
        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
    }

    [Fact]
    public void GatedWarningsNotAsErrorsEntry_IsAFindingNamingTheProperty()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <WarningsNotAsErrors>CA1031</WarningsNotAsErrors>"));

        Finding finding = Assert.Single(Scan([], ["CA1031"]).Findings);

        Assert.Equal("SY-NOWARN", finding.RuleId);
        Assert.Equal("CA1031 is listed in WarningsNotAsErrors", finding.Message);
        Assert.StartsWith("Directory.Build.props:3:", FindingFormat.Where(finding), StringComparison.Ordinal);
    }

    [Fact]
    public void NoWarnLine_IsNotALocationForWarningsNotAsErrors()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <NoWarn>CA1031</NoWarn>"));

        Finding finding = Assert.Single(Scan([], ["CA1031"]).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.Equal("CA1031 is listed in WarningsNotAsErrors" + Outside, finding.Message);
    }

    [Theory]
    [InlineData("CS8784")]
    [InlineData("CS8785")]
    public void NoWarnOfAFailedGeneratorId_IsAFindingAtItsLine(string id)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith($"    <NoWarn>$(NoWarn);{id}</NoWarn>"));

        CheckReport report = Scan([id]);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-NOWARN", finding.RuleId);
        Assert.Equal($"{id} is listed in NoWarn", finding.Message);
        Assert.StartsWith("Directory.Build.props:3:", FindingFormat.Where(finding), StringComparison.Ordinal);
        Assert.Equal(CheckStatus.Findings, report.Status);
    }

    [Fact]
    public void FailedGeneratorReportedAsAWarningUnderWarningsNotAsErrors_IsAProblemAndAFinding()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <WarningsNotAsErrors>CS8785</WarningsNotAsErrors>"));
        _ = _repo.AddWith(
            "App",
            "net10.0",
            p => p with { WarningsNotAsErrors = ["CS8785"], ProjectPath = _repo.FullPath("src/App/App.csproj") },
            new Diag("CS8785", "warning", file, Message: "generator failed"));

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal("CS8785", Assert.Single(report.Problems).Id);
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-NOWARN", finding.RuleId);
        Assert.Equal("CS8785 is listed in WarningsNotAsErrors", finding.Message);
        Assert.StartsWith("Directory.Build.props:3:", FindingFormat.Where(finding), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1701")]
    [InlineData("CS1591")]
    [InlineData("CA1861")]
    [InlineData("MA9999")]
    [InlineData("")]
    public void EntryThatIsNotGated_IsNotAFinding(string entry)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith($"    <NoWarn>$(NoWarn);{entry}</NoWarn>"));

        CheckReport report = Scan([entry], [entry]);

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Fact]
    public void GatedEntryWithoutABuildFileLine_IsAFindingAtTheProjectFile()
    {
        CheckReport report = Scan(["CA1031"]);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-NOWARN", finding.RuleId);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        Assert.Equal("CA1031 is listed in NoWarn" + Outside, finding.Message);
    }

    [Fact]
    public void ProjectFileOutsideTheRepository_KeepsItsAbsolutePath()
    {
        string project = _repo.OutsidePath("App.csproj");

        Finding finding = Assert.Single(Scan(["CA1031"], projectPath: project).Findings);

        Assert.Equal(project.Replace('\\', '/') + ":1:1", FindingFormat.Where(finding));
        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullProjectPath_FallsBackToTheProjectName()
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with { NoWarn = ["CA1031"], ProjectPath = null });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.EndsWith("App", finding.Path, StringComparison.Ordinal);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal(1, finding.StartColumn);
        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ca1031", "<NoWarn>CA1031</NoWarn>")]
    [InlineData("CA1031", "<NoWarn>ca1031</NoWarn>")]
    [InlineData("ca1031", "<nowarn>ca1031</nowarn>")]
    public void IdsAndElementNames_CompareCaseInsensitively(string entry, string element)
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    " + element));

        Finding finding = Assert.Single(Scan([entry]).Findings);

        Assert.Equal("CA1031 is listed in NoWarn", finding.Message);
        Assert.StartsWith("Directory.Build.props:3:", FindingFormat.Where(finding), StringComparison.Ordinal);
    }

    [Fact]
    public void CommaSeparatedEntry_IsSplitIntoOneFindingPerGatedId()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <NoWarn>CA1031,CA1707</NoWarn>"));

        CheckReport report = Scan(["CA1031,CA1707"]);

        Assert.Equal(
            ["CA1031 is listed in NoWarn", "CA1707 is listed in NoWarn"],
            [.. report.Findings.Select(f => f.Message).Order(StringComparer.Ordinal)]);
        Assert.All(report.Findings, f => Assert.Equal(3, f.StartLine));
        Assert.Equal(2, report.Findings.Select(f => f.StartColumn).Distinct().Count());
    }

    [Fact]
    public void MultiLineElement_LocatesTheLineOfTheId()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <NoWarn>",
            "      $(NoWarn);",
            "      CA1031",
            "    </NoWarn>"));

        Finding finding = Assert.Single(Scan(["CA1031"]).Findings);

        Assert.Equal("Directory.Build.props:5:7", FindingFormat.Where(finding));
        Assert.DoesNotContain(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IdOutsideTheElement_IsNotALocation()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <NoWarn>CA1707</NoWarn>",
            "    <Description>CA1031</Description>"));

        Finding finding = Assert.Single(Scan(["CA1031"]).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void SelfClosingElement_DoesNotMakeLaterLinesCount()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith(
            "    <NoWarn />",
            "    <Description>CA1031</Description>"));

        Finding finding = Assert.Single(Scan(["CA1031"]).Findings);

        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IdThatOnlyContainsTheEntry_IsNotAWholeWord()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <NoWarn>CA10311;XCA1031</NoWarn>"));

        Finding finding = Assert.Single(Scan(["CA1031"]).Findings);

        Assert.EndsWith(Outside, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectFileAndPropsFile_AreBothLocations()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <NoWarn>CA1031</NoWarn>"));
        _ = _repo.WriteSource("src/App/App.csproj", PropsWith("    <NoWarn>$(NoWarn);CA1031</NoWarn>"));
        _ = _repo.WriteSource("build/Extra.targets", PropsWith("    <NoWarn>CA1031</NoWarn>"));

        CheckReport report = Scan(["CA1031"]);

        Assert.Equal(
            ["Directory.Build.props", "build/Extra.targets", "src/App/App.csproj"],
            [.. report.Findings.Select(f => f.Path).Order(StringComparer.Ordinal)]);
        Assert.All(report.Findings, f => Assert.DoesNotContain(Outside, f.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("obj/Generated.props")]
    [InlineData("bin/Release/Local.targets")]
    [InlineData("node_modules/pkg/x.props")]
    [InlineData("packages/pkg/x.props")]
    [InlineData("artifacts/x.props")]
    [InlineData(".vs/x.props")]
    public void BuildFilesInExcludedPlaces_AreNotLocations(string path)
    {
        _ = _repo.WriteSource(path, PropsWith("    <NoWarn>CA1031</NoWarn>"));

        Finding finding = Assert.Single(Scan(["CA1031"]).Findings);

        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void BuildFileNamedLikeThePackagesOwn_IsAnOrdinaryLocation()
    {
        // Changed by design: a buildTransitive folder is not an excluded place any more.
        _ = _repo.WriteSource("src/App/buildTransitive/Sy11a.Analyzers.props", PropsWith("    <NoWarn>CA1031</NoWarn>"));

        Finding finding = Assert.Single(Scan(["CA1031"]).Findings);

        Assert.StartsWith("src/App/buildTransitive/Sy11a.Analyzers.props:3:", FindingFormat.Where(finding), StringComparison.Ordinal);
    }

    [Fact]
    public void OneGatedIdLocated_TheOtherFallsBackToTheProjectFile()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <NoWarn>CA1031</NoWarn>"));

        CheckReport report = Scan(["CA1031", "CA1707"]);

        Assert.Equal(2, report.Findings.Count);
        Assert.Contains(report.Findings, f => f.Path is "Directory.Build.props" && f.Message is "CA1031 is listed in NoWarn");
        Assert.Contains(report.Findings, f => f.Path is "src/App/App.csproj" && f.Message == "CA1707 is listed in NoWarn" + Outside);
    }

    [Fact]
    public void SameEntryInTwoProjects_IsOneFindingListingBoth()
    {
        _ = _repo.WriteSource("Directory.Build.props", PropsWith("    <NoWarn>CA1031</NoWarn>"));
        _ = _repo.AddScanned("Beta", "net10.0", p => p with { NoWarn = ["CA1031"] });
        _ = _repo.AddScanned("Alpha", "net10.0", p => p with { NoWarn = ["CA1031"] });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(["Alpha", "Beta"], finding.Projects);
    }
}
