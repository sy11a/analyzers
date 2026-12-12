using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class CoverageReportReaderTests
{
    private static readonly string[] _headProjects = ["src/Lib/Lib.csproj", "src/Lib.Tests/Lib.Tests.csproj"];

    private static readonly string[] _solutionProjects = ["src/Lib", "src/Lib.Tests"];

    private static string Report(string sourceDirectory, params (int Line, int Hits)[] lines)
    {
        string elements = string.Concat(lines.Select(static l => string.Create(
            CultureInfo.InvariantCulture, $"""<line number="{l.Line}" hits="{l.Hits}" branch="False" />""")));
        return $"""<coverage><sources><source>{sourceDirectory}/</source></sources><packages><package name="P"><classes><class name="C" filename="Lib/A.cs"><lines>{elements}</lines></class></classes></package></packages></coverage>""";
    }

    private static List<TestProject> TestProjects()
    {
        return
        [
            new TestProject(
                "Lib.Tests",
                "/abs/src/Lib.Tests/Lib.Tests.csproj",
                "src/Lib.Tests/Lib.Tests.csproj",
                "/abs/bin/Lib.Tests.dll",
                new TestTierLimit("small", 5, "5m")),
        ];
    }

    private static ChangedLines ChangedA()
    {
        return new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["src/Lib/A.cs"] = new ChangedFileLines(WholeFile: true, []),
        }, NoRepositoryRoot.Value);
    }

    private static (List<Finding> Findings, List<ToolProblem> Problems) Run(TempDirectory repo, params string[] runDirectories)
    {
        List<Finding> findings = [];
        List<ToolProblem> problems = [];
        CoverageReportReader.Evaluate(runDirectories, repo.Path, ChangedA(), TestProjects(), _headProjects, _solutionProjects, findings, problems);
        return (findings, problems);
    }

    [Fact]
    public void OnlyTopLevelCoberturaReports_AreRead()
    {
        using TempDirectory repo = new();
        string source = repo.Combine("src");
        string run = repo.Combine("run", "001-Lib.Tests");
        _ = repo.WriteFile("run/001-Lib.Tests/coverage.cobertura.20260101.xml", Report(source, (1, 1), (2, 0)));
        _ = repo.WriteFile("run/001-Lib.Tests/retry/coverage.cobertura.20260102.xml", Report(source, (1, 1), (2, 1)));
        _ = repo.WriteFile("run/001-Lib.Tests/coverage.json", "not xml at all");

        (List<Finding> findings, List<ToolProblem> problems) = Run(repo, run);

        Assert.Empty(problems);
        Finding finding = Assert.Single(findings);
        Assert.Equal("src/Lib/A.cs", finding.Path);
        Assert.Equal(2, finding.StartLine);
        Assert.Contains("(1/2)", finding.Message, StringComparison.Ordinal);
    }

    // Making a file unreadable portably is not possible (a root user reads
    // anything), so malformed content stands in for an unreadable report.
    [Fact]
    public void MalformedReport_BecomesSytRun_AndTheOtherReportsStillCount()
    {
        using TempDirectory repo = new();
        string source = repo.Combine("src");
        string first = repo.Combine("run", "001-A");
        string second = repo.Combine("run", "002-B");
        _ = repo.WriteFile("run/001-A/coverage.cobertura.1.xml", "<coverage><sources>");
        _ = repo.WriteFile("run/002-B/coverage.cobertura.2.xml", Report(source, (1, 0)));

        (List<Finding> findings, List<ToolProblem> problems) = Run(repo, first, second);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("run/001-A/coverage.cobertura.1.xml", problem.Message, StringComparison.Ordinal);
        Finding finding = Assert.Single(findings);
        Assert.Equal("src/Lib/A.cs", finding.Path);
        Assert.Contains("(0/1)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RunDirectoryWithoutReports_GivesTheNoReportNote()
    {
        using TempDirectory repo = new();
        string run = repo.Combine("run", "001-Lib.Tests");
        _ = Directory.CreateDirectory(run);

        (List<Finding> findings, List<ToolProblem> problems) = Run(repo, run);

        Assert.Empty(problems);
        Finding finding = Assert.Single(findings);
        Assert.Equal("src/Lib/A.cs", finding.Path);
        Assert.StartsWith("no coverage report was found", finding.Message, StringComparison.Ordinal);
    }
}
