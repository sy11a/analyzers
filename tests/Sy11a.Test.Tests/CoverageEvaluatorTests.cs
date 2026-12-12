using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Test.Tests;

public sealed class CoverageEvaluatorTests
{
    private const string Root = "/repo";
    private const string NoReportMessage =
        "no coverage report was found in any test run directory; changed-lines coverage was not measured";

    private static readonly string[] _projects = ["src/Lib", "src/Lib.Tests"];
    private static readonly string[] _solutionProjects = ["src/Lib", "src/Lib.Tests"];
    private static readonly string[] _tests = ["src/Lib.Tests"];
    private static readonly string[] _projectsWithFixture = ["src/Lib", "src/Lib.Tests", "src/Fixture"];

    private static string Report(string filename, params (int Line, int Hits)[] lines)
    {
        string elements = string.Concat(lines.Select(static l => string.Create(
            CultureInfo.InvariantCulture, $"""<line number="{l.Line}" hits="{l.Hits}" branch="False" />""")));
        return $"""<coverage><sources><source>/repo/src/</source></sources><packages><package name="P"><classes><class name="C" filename="{filename}"><lines>{elements}</lines></class></classes></package></packages></coverage>""";
    }

    private static ChangedLines Changed(params (string Path, ChangedFileLines Lines)[] entries) => NoRepositoryRoot.Of(entries);

    private static ChangedFileLines Whole() => new(WholeFile: true, []);

    private static (List<Finding> Findings, List<ToolProblem> Problems) Evaluate(
        (string ReportPath, string? Xml, string? ReadError)[] reports,
        ChangedLines changed)
        => CoverageEvaluator.Evaluate(reports, Root, static _ => true, changed, _projects, _solutionProjects, _tests);

    [Fact]
    public void TwoReportsCoveringTheSameFile_AreMergedBeforeTheEvaluation()
    {
        (string, string?, string?)[] reports =
        [
            ("/repo/run/1/coverage.cobertura.1.xml", Report("Lib/A.cs", (1, 1), (2, 0)), null),
            ("/repo/run/2/coverage.cobertura.2.xml", Report("Lib/A.cs", (1, 0), (2, 1)), null),
        ];

        (List<Finding> findings, List<ToolProblem> problems) = Evaluate(reports, Changed(("src/Lib/A.cs", Whole())));

        Assert.Empty(findings);
        Assert.Empty(problems);
    }

    [Fact]
    public void ReportWithAReadError_IsAProblemNamingItsRelativePath_AndTheOthersStillCount()
    {
        (string, string?, string?)[] reports =
        [
            ("/repo/run/1/coverage.cobertura.1.xml", null, "access denied"),
            ("/repo/run/2/coverage.cobertura.2.xml", Report("Lib/A.cs", (1, 0)), null),
        ];

        (List<Finding> findings, List<ToolProblem> problems) = Evaluate(reports, Changed(("src/Lib/A.cs", Whole())));

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("run/1/coverage.cobertura.1.xml", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("/repo/run", problem.Message, StringComparison.Ordinal);
        Assert.Contains("access denied", problem.Message, StringComparison.Ordinal);
        Finding finding = Assert.Single(findings);
        Assert.Equal("src/Lib/A.cs", finding.Path);
        Assert.Contains("(0/1)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MalformedReport_IsAProblemNamingItsRelativePath_AndTheOthersStillCount()
    {
        (string, string?, string?)[] reports =
        [
            ("/repo/run/1/coverage.cobertura.1.xml", "<coverage><sources>", null),
            ("/repo/run/2/coverage.cobertura.2.xml", Report("Lib/A.cs", (1, 0)), null),
        ];

        (List<Finding> findings, List<ToolProblem> problems) = Evaluate(reports, Changed(("src/Lib/A.cs", Whole())));

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("run/1/coverage.cobertura.1.xml", problem.Message, StringComparison.Ordinal);
        _ = Assert.Single(findings);
    }

    [Fact]
    public void ReportWithNullXmlAndNoError_IsAProblemToo()
    {
        (string, string?, string?)[] reports =
        [
            ("/repo/run/1/coverage.cobertura.1.xml", null, null),
            ("/repo/run/2/coverage.cobertura.2.xml", Report("Lib/A.cs", (1, 1)), null),
        ];

        (List<Finding> findings, List<ToolProblem> problems) = Evaluate(reports, Changed(("src/Lib/A.cs", Whole())));

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("run/1/coverage.cobertura.1.xml", problem.Message, StringComparison.Ordinal);
        Assert.Empty(findings);
    }

    [Fact]
    public void NoReadableReport_GivesExactlyOneNoteAtLineOneOfTheFirstChangedProductionCsPath()
    {
        (string, string?, string?)[] reports = [("/repo/run/1/coverage.cobertura.1.xml", null, "access denied")];
        ChangedLines changed = Changed(
            ("src/Lib/B.cs", Whole()),
            ("src/Lib/A.cs", Whole()),
            ("src/Lib.Tests/T.cs", Whole()),
            ("README.md", Whole()));

        (List<Finding> findings, List<ToolProblem> problems) = Evaluate(reports, changed);

        Finding finding = Assert.Single(findings);
        Assert.Equal("SYT-COVERAGE", finding.RuleId);
        Assert.Equal("note", finding.Level);
        Assert.Equal(NoReportMessage, finding.Message);
        Assert.Equal("src/Lib/A.cs", finding.Path);
        Assert.Equal(1, finding.StartLine);
        Assert.Equal(1, finding.EndLine);
        _ = Assert.Single(problems);
    }

    [Fact]
    public void NoReportsAtAll_GivesTheSameNote_AndNoProblem()
    {
        (List<Finding> findings, List<ToolProblem> problems) = Evaluate([], Changed(("src/Lib/A.cs", Whole())));

        Assert.Equal(NoReportMessage, Assert.Single(findings).Message);
        Assert.Empty(problems);
    }

    [Fact]
    public void NoReadableReport_GivesNoNote_WhenEveryChangedCsPathIsATestOrADeletion()
    {
        ChangedLines changed = Changed(
            ("src/Lib.Tests/T.cs", Whole()),
            ("src/Lib/Gone.cs", new ChangedFileLines(WholeFile: false, [])),
            ("README.md", Whole()));

        (List<Finding> findings, List<ToolProblem> problems) = Evaluate([], changed);

        Assert.Empty(findings);
        Assert.Empty(problems);
    }

    [Fact]
    public void NoReadableReport_IgnoresPathsOutsideTheSolutionGraph_WhenPinningTheNote()
    {
        ChangedLines onlyOutside = Changed(("src/Fixture/A.cs", Whole()));
        ChangedLines both = Changed(("src/Fixture/A.cs", Whole()), ("src/Lib/Z.cs", Whole()));

        (List<Finding> noFindings, _) = CoverageEvaluator.Evaluate(
            [], Root, static _ => true, onlyOutside, _projectsWithFixture, _solutionProjects, _tests);
        (List<Finding> findings, _) = CoverageEvaluator.Evaluate(
            [], Root, static _ => true, both, _projectsWithFixture, _solutionProjects, _tests);

        Assert.Empty(noFindings);
        Finding finding = Assert.Single(findings);
        Assert.Equal("src/Lib/Z.cs", finding.Path);
        Assert.Equal(NoReportMessage, finding.Message);
    }
}
