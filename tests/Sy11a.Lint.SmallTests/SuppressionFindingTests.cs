using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class SuppressionFindingTests : IDisposable
{
    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf([.. TestRepo.SuppressibleRules, ("CA1031", "error"), ("MA0214", "error"), ("CA1707", "none")]),
    };

    public void Dispose() => _repo.Dispose();

    private CheckReport BuildWith(string ruleId, params DiagSuppression[] suppressions)
    {
        _repo.AddSuppressed(ruleId, analyzers: null, suppressions);
        return _repo.Build();
    }

    [Fact]
    public void PragmaSuppressionOfGatedRule_IsOneFindingAtTheSuppressedLocation()
    {
        CheckReport report = BuildWith("CA1031", DiagSuppression.Pragma);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SUPPRESS", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("CA1031 is suppressed by #pragma warning disable", finding.Message);
        Assert.Equal("src/A.cs:3:5", FindingFormat.Where(finding));
        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
    }

    [Fact]
    public void SuppressMessageOfGatedRule_IsAFindingNamingTheAttribute()
    {
        CheckReport report = BuildWith("CA1031", DiagSuppression.SuppressMessage);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SUPPRESS", finding.RuleId);
        Assert.Equal("CA1031 is suppressed by [SuppressMessage]", finding.Message);
        Assert.Equal("src/A.cs:3:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void PackageOwnSuppressor_IsNotAFinding()
    {
        CheckReport report = BuildWith("CA1515", DiagSuppression.Suppressor("SYS0001"));

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
    }

    [Theory]
    [MemberData(nameof(SuppressorPairs.Allowlisted), MemberType = typeof(SuppressorPairs))]
    public void AllowlistedSuppressorPair_IsNotAFinding(string suppressor, string ruleId)
    {
        CheckReport report = BuildWith(ruleId, DiagSuppression.Suppressor(suppressor));

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Equal(0, report.ExitCode);
    }

    [Theory]
    [InlineData("SYS0001", "CA1031")]
    [InlineData("SYS0001", "CA1822")]
    [InlineData("SYS0001", "MA0182")]
    [InlineData("SYS0002", "CA1515")]
    [InlineData("SYS0002", "CA1822")]
    [InlineData("SYS0003", "CA1515")]
    [InlineData("SYS0003", "MA0182")]
    [InlineData("SYS0003", "CA1822")]
    [InlineData("SYS0004", "CA1515")]
    [InlineData("SYS0004", "CA1822")]
    [InlineData("SYS0005", "MA0214")]
    [InlineData("SYS0005", "CA1822")]
    [InlineData("SYS0005", "MA0053")]
    [InlineData("SYS0006", "CA1515")]
    [InlineData("SYS0006", "CA1822")]
    [InlineData("MAS0003", "CA1822")]
    [InlineData("MAS0001", "CA1515")]
    [InlineData("MAS0004", "IDE0058")]
    [InlineData("xUnitSuppress-CA1515", "CA1822")]
    public void AllowlistedSuppressorOnAnotherRule_IsAFindingNamingIt(string suppressor, string ruleId)
    {
        CheckReport report = BuildWith(ruleId, DiagSuppression.Suppressor(suppressor));

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SUPPRESS", finding.RuleId);
        Assert.Equal($"{ruleId} is suppressed by DiagnosticSuppressor {suppressor}", finding.Message);
        Assert.Equal("src/A.cs:3:5", FindingFormat.Where(finding));
        Assert.Equal(1, report.ExitCode);
    }

    [Theory]
    [InlineData("SYS0010", "CA1515")]
    [InlineData("SYS0010", "MA0182")]
    [InlineData("MAS0005", "CA1822")]
    [InlineData("XYZ0001", "CA1515")]
    [InlineData("xUnitSuppress-CA1822", "CA1822")]
    public void UnknownSuppressorOnAGatedRule_IsAFindingNamingIt(string suppressor, string ruleId)
    {
        CheckReport report = BuildWith(ruleId, DiagSuppression.Suppressor(suppressor));

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SUPPRESS", finding.RuleId);
        Assert.Equal($"{ruleId} is suppressed by DiagnosticSuppressor {suppressor}", finding.Message);
    }

    // #1221: a custom analyzer controls its descriptor id, and the id reaches the SY-SUPPRESS message: a line break, a
    // backtick and a backslash in it are written out, so the id cannot end the line or close an inline code span.
    [Theory]
    [InlineData("XYZ\n0001", "XYZ\\u000A0001")]
    [InlineData("XYZ`0001", "XYZ\\u00600001")]
    [InlineData("XYZ\\u000A", "XYZ\\\\u000A")]
    [InlineData("XYZ\u202E0001", "XYZ\\u202E0001")]
    public void ASuppressorIdWithALineBreakOrABacktick_IsNeutralisedInTheMessage(string suppressor, string shown)
    {
        CheckReport report = BuildWith("CA1031", DiagSuppression.Suppressor(suppressor));

        Assert.Equal($"CA1031 is suppressed by DiagnosticSuppressor {shown}", Assert.Single(report.Findings).Message);
    }

    // #1221: a suppression type the gate does not know is named as it is, so it is neutralised the same way.
    [Fact]
    public void AnUnknownSuppressionTypeWithALineBreak_IsNeutralisedInTheMessage()
    {
        CheckReport report = BuildWith("CA1031", new DiagSuppression("Something\n`Else`"));

        Assert.Equal("CA1031 is suppressed by Something\\u000A\\u0060Else\\u0060", Assert.Single(report.Findings).Message);
    }

    [Theory]
    [InlineData("sys0001", "CA1515")]
    [InlineData("Sys0001", "CA1515")]
    [InlineData("xunitsuppress-ca1515", "CA1515")]
    [InlineData("mas0001", "CA1822")]
    public void SuppressorIdCase_MustMatchExactly(string suppressor, string ruleId)
    {
        CheckReport report = BuildWith(ruleId, DiagSuppression.Suppressor(suppressor));

        Assert.Equal(
            $"{ruleId} is suppressed by DiagnosticSuppressor {suppressor}",
            Assert.Single(report.Findings).Message);
    }

    [Fact]
    public void AllowlistedSuppressorFirstThenAnotherSuppressor_ReportsTheOther()
    {
        CheckReport report = BuildWith("CA1515", DiagSuppression.Suppressor("SYS0001"), DiagSuppression.Suppressor("MAS0003"));

        Assert.Equal("CA1515 is suppressed by DiagnosticSuppressor MAS0003", Assert.Single(report.Findings).Message);
    }

    [Fact]
    public void ForeignSuppressor_IsAFindingNamingIt()
    {
        CheckReport report = BuildWith("CA1031", DiagSuppression.Suppressor("XYZ0001"));

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-SUPPRESS", finding.RuleId);
        Assert.Equal("CA1031 is suppressed by DiagnosticSuppressor XYZ0001", finding.Message);
        Assert.Equal("src/A.cs:3:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void PackageSuppressorFirstThenPragma_ReportsThePragma()
    {
        CheckReport report = BuildWith("CA1515", DiagSuppression.Suppressor("SYS0001"), DiagSuppression.Pragma);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("CA1515 is suppressed by #pragma warning disable", finding.Message);
        Assert.Equal("src/A.cs:3:5", FindingFormat.Where(finding));
    }

    [Fact]
    public void SeveralForeignSuppressions_AreOneFindingForTheFirst()
    {
        CheckReport report = BuildWith("CA1031", DiagSuppression.SuppressMessage, DiagSuppression.Pragma);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("CA1031 is suppressed by [SuppressMessage]", finding.Message);
    }

    [Fact]
    public void UnknownSuppressionType_IsNamedInTheMessage()
    {
        CheckReport report = BuildWith("CA1031", new DiagSuppression("Something Else"));

        Assert.Equal("CA1031 is suppressed by Something Else", Assert.Single(report.Findings).Message);
    }

    [Theory]
    [InlineData("MA9999")]
    [InlineData("CS0618")]
    [InlineData("CA1707")]
    public void SuppressedRuleThatIsNotGated_IsIgnored(string ruleId)
    {
        CheckReport report = BuildWith(ruleId, DiagSuppression.Pragma);

        Assert.Empty(report.Findings);
        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Equal(0, report.ExitCode);
    }

    [Fact]
    public void UnsuppressedGatedRule_StaysItsOwnFinding()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0", new Diag("CA1031", "warning", file));

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("CA1031", finding.RuleId);
    }

    [Fact]
    public void SameSuppressedResultInTwoTargetFrameworks_IsOneFindingWithBoth()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        Diag diag = new("CA1031", "warning", file, 3, 5, Suppressions: [DiagSuppression.Pragma]);
        _ = _repo.AddProject("App", "net10.0", diag);
        _ = _repo.AddProject("App", "net9.0", diag);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(["App"], finding.Projects);
        Assert.Equal(["net10.0", "net9.0"], finding.TargetFrameworks);
    }

    [Fact]
    public void ReportRuleList_CarriesTheSuppressRuleText()
    {
        CheckReport report = BuildWith("CA1031", DiagSuppression.Pragma);

        RuleInfo rule = Assert.Single(report.Rules);

        Assert.True(BypassRules.TryGet("SY-SUPPRESS", out RuleInfo? expected));
        Assert.Equal(expected, rule);
        Assert.Equal("A gated rule is suppressed in source", rule.Title);
        Assert.NotNull(rule.Why);
        Assert.NotNull(rule.Do);
        Assert.NotNull(rule.Not);
        Assert.Null(rule.HelpUri);
    }
}
