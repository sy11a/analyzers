using System.Globalization;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The graph run dir as the targets write it: a `*.test.txt` facts file (TestFactsReader's key=value lines) and a
// `*.untested.txt` file (project, `ownCompile=<n>`, counted references) per project evaluation.
public sealed class UntestedFindingsTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public UntestedFindingsTests()
    {
        GraphDirectory = _temp.Combine("graph");
        _ = Directory.CreateDirectory(GraphDirectory);
    }

    public void Dispose() => _temp.Dispose();

    private string GraphDirectory { get; }

    private string Project(string name) => _temp.Combine("src", name, name + ".csproj").Replace('\\', '/');

    private void WriteProject(string name, string isTestProject, string tier, int ownCompile, params string[] references)
    {
        string project = Project(name);
        _ = _temp.WriteFile($"graph/{name}.test.txt", string.Join('\n',
            $"project={project}",
            $"isTestProject={isTestProject}",
            "isTestingPlatformApplication=",
            $"tier={tier}",
            "targetPath=",
            "targetFrameworks=",
            "langVersion=",
            "targetFramework=net10.0"));
        _ = _temp.WriteFile($"graph/{name}.untested.txt", string.Join('\n',
            [project, "ownCompile=" + ownCompile.ToString(CultureInfo.InvariantCulture), .. references.Select(r => Project(r))]));
    }

    private void WriteRepository()
    {
        WriteProject("Lib", string.Empty, string.Empty, 2);
        WriteProject("Other", string.Empty, string.Empty, 1);
        WriteProject("Content", string.Empty, string.Empty, 0);
        WriteProject("Support", string.Empty, "small", 1, "Other");
        WriteProject("Lib.Tests", "true", "small", 1, "Lib", "Support");
    }

    [Fact]
    public void For_UntestedProductionProject_IsOneErrorAtLineOneOfItsRepoRelativeProjectFile()
    {
        WriteRepository();

        Finding finding = Assert.Single(UntestedFindings.For(GraphDirectory, _temp.Path, limitTo: null));

        // Rule, level, path, the 1:1-1:1 region, and no projects or target frameworks attached.
        Assert.Equal(
            ("SYT-UNTESTED", "error", "src/Other/Other.csproj", 1, 1, 1, 1, 0, 0),
            (finding.RuleId, finding.Level, finding.Path, finding.StartLine, finding.StartColumn, finding.EndLine, finding.EndColumn,
                finding.Projects.Count, finding.TargetFrameworks.Count));
        Assert.Contains("src/Other/Other.csproj", finding.Message, StringComparison.Ordinal);
        Assert.Contains("0001 R-061", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_SeveralUntestedProjects_AreReportedInPathOrder()
    {
        WriteRepository();
        WriteProject("Alpha", string.Empty, string.Empty, 1);

        List<Finding> findings = UntestedFindings.For(GraphDirectory, _temp.Path, limitTo: null);

        Assert.Equal(["src/Alpha/Alpha.csproj", "src/Other/Other.csproj"], findings.Select(f => f.Path), StringComparer.Ordinal);
    }

    [Fact]
    public void For_LimitToWithoutTheUntestedProject_ReportsNothing()
    {
        WriteRepository();
        HashSet<string> limitTo = new([Project("Lib")], StringComparer.Ordinal);

        Assert.Empty(UntestedFindings.For(GraphDirectory, _temp.Path, limitTo));
    }

    [Fact]
    public void For_LimitToWithTheUntestedProject_ReportsIt()
    {
        WriteRepository();
        HashSet<string> limitTo = new([Project("Lib"), Project("Other")], StringComparer.Ordinal);

        Finding finding = Assert.Single(UntestedFindings.For(GraphDirectory, _temp.Path, limitTo));

        Assert.Equal("src/Other/Other.csproj", finding.Path);
    }

    [Fact]
    public void For_EveryProductionProjectTested_ReportsNothing()
    {
        WriteRepository();
        WriteProject("Other.Tests", "True", "medium", 1, "Other");

        Assert.Empty(UntestedFindings.For(GraphDirectory, _temp.Path, limitTo: null));
    }

    [Fact]
    public void For_ProjectOutsideTheRepository_KeepsItsFullPath()
    {
        WriteRepository();
        string repositoryRoot = _temp.Combine("elsewhere");

        List<Finding> findings = UntestedFindings.For(GraphDirectory, repositoryRoot, limitTo: null);

        Assert.Equal([Project("Other")], findings.Select(f => f.Path), StringComparer.Ordinal);
    }

    [Fact]
    public void For_FactsWithoutUntestedInputs_ReportsNothing()
    {
        _ = _temp.WriteFile("graph/lib.test.txt", $"project={Project("Lib")}");

        Assert.Empty(UntestedFindings.For(GraphDirectory, _temp.Path, limitTo: null));
    }
}
