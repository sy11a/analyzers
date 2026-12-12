using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// SY-ROSLYN in the report (R-022): one problem per distinct compiler version and run, naming the version and the floor.
/// </summary>
public sealed class RoslynFloorReportTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private CompiledProject AddProject(string name, string? driverVersion, params Diag[] diagnostics)
        => _repo.AddRaw(name, "net10.0", TestRepo.BuildLog(diagnostics, driverVersion));

    private static ToolProblem[] RoslynProblems(CheckReport report)
        => [.. report.Problems.Where(p => p.Id is "SY-ROSLYN")];

    [Fact]
    public void SeveralProjectsWithTheSame47Driver_GiveOneProblemNamingBothVersions()
    {
        _ = AddProject("A", "4.7.0-3.23211.1 (abc)");
        _ = AddProject("B", "4.7.0-3.23211.1 (abc)");
        _ = AddProject("C", "4.7.0 (def)");

        CheckReport report = _repo.Build();

        ToolProblem problem = Assert.Single(RoslynProblems(report));
        Assert.Contains("4.7.0", problem.Message, StringComparison.Ordinal);
        Assert.Contains(RoslynFloor.VersionString, problem.Message, StringComparison.Ordinal);
        Assert.Equal(2, report.ExitCode);
    }

    [Fact]
    public void EachDistinctVersionBelowTheFloor_IsNamedOnce()
    {
        _ = AddProject("A", "4.7.0");
        _ = AddProject("B", "4.6.0");
        _ = AddProject("C", "4.7.0");
        _ = AddProject("D", "4.6.0-x");

        ToolProblem[] problems = RoslynProblems(_repo.Build());

        Assert.Equal(2, problems.Length);
        _ = Assert.Single(problems, p => p.Message.Contains("Roslyn 4.7.0,", StringComparison.Ordinal));
        _ = Assert.Single(problems, p => p.Message.Contains("Roslyn 4.6.0,", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingDriverVersion_IsNamedUnknownOnce()
    {
        _ = AddProject("A", driverVersion: null);
        _ = AddProject("B", driverVersion: null);
        _ = AddProject("C", driverVersion: "not a version");

        ToolProblem problem = Assert.Single(RoslynProblems(_repo.Build()));

        Assert.Contains("Roslyn unknown", problem.Message, StringComparison.Ordinal);
        Assert.Contains(RoslynFloor.VersionString, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DriverAtOrAboveTheFloor_GivesNoProblemAndKeepsTheFindings()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = AddProject("A", "4.8.0", new Diag("MA0001", "warning", file));
        _ = AddProject("B", "4.14.0-3.25262.10 (8edf7bf6)");
        _ = AddProject("C", "5.0.0-2.25472.1 (abc)");

        CheckReport report = _repo.Build();

        Assert.Empty(RoslynProblems(report));
        Assert.Empty(report.Problems);
        Assert.Equal(1, report.ExitCode);
        _ = Assert.Single(report.Findings);
    }

    [Fact]
    public void FindingsOfACompilerBelowTheFloor_AreNotInTheReport()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = AddProject("Old", "4.7.0", new Diag("MA0001", "warning", file));

        CheckReport report = _repo.Build();

        _ = Assert.Single(RoslynProblems(report));
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void ABuildWithOneOldAndOneCurrentCompiler_ReportsOnlyTheOldOne()
    {
        _ = AddProject("Old", "4.7.0");
        _ = AddProject("New", "4.14.0");

        ToolProblem problem = Assert.Single(RoslynProblems(_repo.Build()));

        Assert.Contains("4.7.0", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("4.14.0", problem.Message, StringComparison.Ordinal);
    }
}
