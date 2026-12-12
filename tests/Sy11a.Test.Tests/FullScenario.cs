using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// A tiny `check --full` world on disk for the R-080 to R-082 section tests (#345): one production
// project `src/A` compiling the given source files (each a class with one method of cyclomatic
// complexity 10, every branch uncovered), one small test project `src/A.Tests`, the Cobertura report
// of its run, the recorded Csc evidence and the project facts the build recorded.
internal sealed class FullScenario : IDisposable
{
    private const string ProductionFacts = "isTestProject=\nisTestingPlatformApplication=\ntier=";

    private readonly List<string> _sources = [];
    private readonly List<string> _coverageClasses = [];

    public FullScenario()
    {
        ProjectA = Repo.Combine("src", "A", "A.csproj");
        ProjectTests = Repo.Combine("src", "A.Tests", "A.Tests.csproj");
    }

    public TempDirectory Repo { get; } = new();

    public TempDirectory Temp { get; } = new();

    public string ProjectA { get; }

    public string ProjectTests { get; }

    // The test project references the production project, so the project is small-tested (R-082 error).
    public bool TestProjectReferencesA { get; set; } = true;

    public void Dispose()
    {
        Repo.Dispose();
        Temp.Dispose();
    }

    // Writes a source file (repo-relative name under src/A) holding one risky class and its coverage entry.
    public void AddRiskySource(string name)
    {
        string className = "C" + _sources.Count.ToString(CultureInfo.InvariantCulture);
        string path = Repo.WriteFile("src/A/" + name, Source(className));
        _sources.Add(name);
        _coverageClasses.Add($"""<class name="{className}" filename="{path}"><lines>{BranchLines()}</lines></class>""");
    }

    // A compiled source that is not written under src/A: a path relative to the project directory.
    public void AddRawSource(string relativeToProject) => _sources.Add(relativeToProject);

    public void WriteCoverageReport(string content = "")
    {
        string xml = content.Length is 0
            ? $"""<coverage><packages><package name="P">{string.Concat(_coverageClasses.Select(static c => "<classes>" + c + "</classes>"))}</package></packages></coverage>"""
            : content;
        _ = Repo.WriteFile("results/coverage.cobertura.1.xml", xml);
    }

    public void WriteFacts()
    {
        _ = Temp.WriteFile("graph/a.test.txt", $"project={ProjectA}\n{ProductionFacts}");
        _ = Temp.WriteFile("graph/t.test.txt", $"project={ProjectTests}\nisTestProject=true\nisTestingPlatformApplication=\ntier=small");
    }

    public ProjectGraph Graph()
    {
        Dictionary<string, IReadOnlyList<string>> edges = new(StringComparer.Ordinal)
        {
            [ProjectA] = [],
            [ProjectTests] = TestProjectReferencesA ? [ProjectA] : [],
        };
        return new ProjectGraph(edges);
    }

    public CscEvidenceIndex Evidence()
    {
        BuildEvidenceProject project = EvidenceFactory.Project(
            ProjectA,
            "net10.0",
            EvidenceFactory.Csc(
                commandLine: null,
                EvidenceFactory.Param("Sources", [.. _sources]),
                EvidenceFactory.Param("References", typeof(object).Assembly.Location),
                EvidenceFactory.Param("DefineConstants", "BIG")));
        return CscEvidenceIndex.Build([EvidenceFactory.Record(project)]);
    }

    public IReadOnlyList<TestProject> TestProjects()
    {
        return
        [
            new TestProject("A.Tests", ProjectTests, "src/A.Tests/A.Tests.csproj", "/abs/A.Tests.dll", new TestTierLimit("small", 5, "5m")),
        ];
    }

    public IReadOnlyList<ProjectRun> Runs()
    {
        return
        [
            new ProjectRun(Repo.Combine("results"), "src/A.Tests/A.Tests.csproj", "small", TimeSpan.Zero, []),
        ];
    }

    public string Render(CancellationToken cancellationToken)
    {
        return FullRuleReport.Build(
            TestProjects(), Runs(), Evidence(), Graph(), Temp.Path, Repo.Path,
            noBuild: false, tiers: null, tierFilterExcludesProjects: false, cancellationToken);
    }

    public AffectedRunInputs Inputs() =>
        AffectedRunInputsBuilder.BuildForFull(Graph(), Evidence(), Temp.Path, Repo.Path);

    private static string Source(string className)
    {
        return $$"""
            class {{className}}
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
    }

    private static string BranchLines()
    {
        return string.Concat(Enumerable.Range(6, 9).Select(static n =>
            string.Create(CultureInfo.InvariantCulture, $"""<line number="{n}" hits="0" branch="True" condition-coverage="0% (0/2)" />""")));
    }
}
