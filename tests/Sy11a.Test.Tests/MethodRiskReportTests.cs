using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class MethodRiskReportTests : IDisposable
{
    private const string Shared = """
        class S
        {
            public int M(int x)
            {
        #if BIG
                if (x > 0) { return 1; }
                if (x > 1) { return 2; }
                if (x > 2) { return 3; }
                if (x > 3) { return 4; }
                if (x > 4) { return 5; }
                if (x > 5) { return 6; }
                if (x > 6) { return 7; }
                if (x > 7) { return 8; }
                if (x > 8) { return 9; }
        #endif
                return 0;
            }
        }
        """;

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private static AffectedRunInputs Inputs(
        ChangedLines changed,
        string[] headProjects,
        string[] production,
        string[] built,
        string[] smallTested)
    {
        HashSet<string> touchedTests = [with(StringComparer.Ordinal)];
        TestChangeAnalysis changes = new([], touchedTests, changed, headProjects);
        HashSet<string> smallTestedSet = new(smallTested, StringComparer.Ordinal);
        HashSet<string> productionSet = new(production, StringComparer.Ordinal);
        HashSet<string> builtSet = new(built, StringComparer.Ordinal);
        return new AffectedRunInputs(changes, [], smallTestedSet, productionSet, builtSet);
    }

    private static ChangedLines Whole(params string[] paths)
        => NoRepositoryRoot.WholeFiles(paths);

    [Fact]
    public void MissingEvidence_IsReportedOnlyForABuiltProductionProjectThatOwnsAChangedCsFile()
    {
        string a = _repo.Combine("src", "A", "A.csproj");
        string b = _repo.Combine("src", "B", "B.csproj");
        string c = _repo.Combine("src", "C", "C.csproj");
        string parent = _repo.Combine("src", "P", "P.csproj");
        AffectedRunInputs inputs = Inputs(
            Whole("src/A/A.cs", "src/B/B.cs", "src/C/README.md", "src/P/Child/X.cs"),
            ["src/A/A.csproj", "src/B/B.csproj", "src/C/C.csproj", "src/P/P.csproj", "src/P/Child/Child.csproj"],
            [a, b, c, parent],
            [a, c, parent],
            []);
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        MethodRiskReport.Evaluate(inputs, [], CscEvidenceIndex.Empty, _repo.Path, findings, problems, TestContext.Current.CancellationToken);

        ToolProblem problem = Assert.Single(problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("src/A/A.csproj", problem.Message, StringComparison.Ordinal);
        Assert.Empty(findings);
    }

    [Fact]
    public void MissingEvidence_IsNotReportedWhenNothingWasBuilt()
    {
        string a = _repo.Combine("src", "A", "A.csproj");
        AffectedRunInputs inputs = Inputs(Whole("src/A/A.cs"), ["src/A/A.csproj"], [a], [], []);
        List<ToolProblem> problems = [];

        MethodRiskReport.Evaluate(inputs, [], CscEvidenceIndex.Empty, _repo.Path, [], problems, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(false, false, "p1")]
    [InlineData(false, true, null)]
    [InlineData(true, false, null)]
    public void LinkedFile_KeepsTheHighestComplexity_TheFirstOwnerName_AndAnySmallTestedOwner(bool firstSmallTested, bool secondSmallTested, string? suffixProject)
    {
        _ = _repo.WriteFile("shared/S.cs", Shared);
        _ = _repo.WriteFile(
            "results/coverage.cobertura.1.xml",
            $"""<coverage><packages><package name="P"><classes><class name="S" filename="{_repo.Path}/shared/S.cs"><lines>{BranchLines()}</lines></class></classes></package></packages></coverage>""");
        string first = _repo.Combine("p1", "p1.csproj");
        string second = _repo.Combine("p2", "P2.csproj");
        BuildEvidenceProject plain = EvidenceFactory.CompiledProject(first, "../shared/S.cs");
        BuildEvidenceProject big = EvidenceFactory.Project(
            second,
            "net10.0",
            EvidenceFactory.Csc(
                commandLine: null,
                EvidenceFactory.Param("Sources", "../shared/S.cs"),
                EvidenceFactory.Param("References", typeof(object).Assembly.Location),
                EvidenceFactory.Param("DefineConstants", "BIG")));
        CscEvidenceIndex index = CscEvidenceIndex.Build([EvidenceFactory.Record(big, plain)]);
        List<string> smallTested = [];
        if (firstSmallTested)
        {
            smallTested.Add(first);
        }

        if (secondSmallTested)
        {
            smallTested.Add(second);
        }

        AffectedRunInputs inputs = Inputs(Whole("shared/S.cs"), [], [second, first], [first, second], [.. smallTested]);
        List<Finding> findings = [];
        List<ToolProblem> problems = [];
        ProjectRun[] runs = [new(_repo.Combine("results"), "tests/T.csproj", "medium", TimeSpan.Zero, [])];

        MethodRiskReport.Evaluate(inputs, runs, index, _repo.Path, findings, problems, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Finding complex = Assert.Single(findings, static f => f.RuleId is "SYT-COMPLEX");
        Assert.Contains("cyclomatic complexity 10 (at least 10)", complex.Message, StringComparison.Ordinal);
        if (suffixProject is null)
        {
            Assert.DoesNotContain("report only", complex.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith($"report only: no small test project references {suffixProject}", complex.Message, StringComparison.Ordinal);
        }
    }

    // #317: git's raw key for a file named `App\\S.cs` is the backslash form; the project's absolute source path reduces to the
    // normalised key `App/S.cs`, so the project still counts as having a changed source.
    [Fact]
    public void ChangedSource_ReachedThroughARawBackslashKey_CountsAsChanged()
    {
        (AffectedRunInputs inputs, CscEvidenceIndex index, ProjectRun[] runs) = BigSourceRun(_repo, "App/S.cs", Whole("App\\S.cs"));
        List<Finding> findings = [];
        List<ToolProblem> problems = [];

        MethodRiskReport.Evaluate(inputs, runs, index, _repo.Path, findings, problems, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        _ = Assert.Single(findings, static f => f.RuleId is "SYT-COMPLEX");
    }

    // One production project compiling `source` (relative to the repo, under BIG), its coverage XML with every branch line
    // missed, and one medium run holding that XML; `changed` is the changed-lines map the inputs carry.
    internal static (AffectedRunInputs Inputs, CscEvidenceIndex Index, ProjectRun[] Runs) BigSourceRun(TempDirectory repo, string source, ChangedLines changed)
    {
        _ = repo.WriteFile(source, Shared);
        _ = repo.WriteFile(
            "results/coverage.cobertura.1.xml",
            $"""<coverage><packages><package name="P"><classes><class name="S" filename="{repo.Path}/{source}"><lines>{BranchLines()}</lines></class></classes></package></packages></coverage>""");
        string project = repo.Combine("p1", "p1.csproj");
        BuildEvidenceProject big = EvidenceFactory.Project(
            project,
            "net10.0",
            EvidenceFactory.Csc(
                commandLine: null,
                EvidenceFactory.Param("Sources", "../" + source),
                EvidenceFactory.Param("References", typeof(object).Assembly.Location),
                EvidenceFactory.Param("DefineConstants", "BIG")));
        CscEvidenceIndex index = CscEvidenceIndex.Build([EvidenceFactory.Record(big)]);
        AffectedRunInputs inputs = Inputs(changed, [], [project], [project], []);
        return (inputs, index, [new ProjectRun(repo.Combine("results"), "tests/T.csproj", "medium", TimeSpan.Zero, [])]);
    }

    internal static ChangedLines WholeFiles(params string[] paths) => Whole(paths);

    private static string BranchLines()
    {
        return string.Concat(Enumerable.Range(6, 9).Select(static n =>
            string.Create(CultureInfo.InvariantCulture, $"""<line number="{n}" hits="0" branch="True" condition-coverage="0% (0/2)" />""")));
    }
}
