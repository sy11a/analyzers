using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class SmallCandidatesReportTests : IDisposable
{
    private const string Stub = "namespace Xunit { public class FactAttribute : System.Attribute { } }";

    private const string Tests = """
        namespace Ns
        {
            public class Clean { [Xunit.Fact] public void F() { } }
            public class Dirty { [Xunit.Fact] public void F() { _ = System.DateTime.Now; } }
        }
        """;

    private const string MediumProject = "tests/A.Tests/A.Tests.csproj";

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private static ProjectRun Run(string project, string tier, string results = "r") => new(results, project, tier, TimeSpan.Zero, []);

    private CscEvidenceIndex IndexWithTests(params string[] projects)
        => CscEvidenceIndex.Build([EvidenceFactory.Record([.. projects.Select(p => CompiledTests(p))])]);

    private BuildEvidenceProject CompiledTests(string project)
    {
        string directory = Path.GetDirectoryName(project)!;
        _ = _repo.WriteFile(Path.Combine(directory, "T.cs"), Tests);
        _ = _repo.WriteFile(Path.Combine(directory, "Xunit.cs"), Stub);
        return EvidenceFactory.CompiledProject(_repo.Combine(project), "T.cs", "Xunit.cs");
    }

    private string Build(CscEvidenceIndex evidence, params ProjectRun[] runs)
        => SmallCandidatesReport.Build(runs, evidence, _repo.Path, TestContext.Current.CancellationToken);

    [Fact]
    public void NoRuns_GiveAnEmptyString()
        => Assert.Equal(string.Empty, Build(CscEvidenceIndex.Empty));

    [Fact]
    public void ASmallRunOnly_GivesAnEmptyString()
    {
        CscEvidenceIndex evidence = IndexWithTests("tests/S.Tests/S.Tests.csproj");

        Assert.Equal(string.Empty, Build(evidence, Run("tests/S.Tests/S.Tests.csproj", "small")));
    }

    [Fact]
    public void ASmallRun_NextToAMediumRun_IsIgnored()
    {
        CscEvidenceIndex evidence = IndexWithTests(MediumProject);

        string markdown = Build(evidence, Run("tests/S.Tests/S.Tests.csproj", "small"), Run(MediumProject, "medium"));

        Assert.Contains("1 of 2 (50.0%)", markdown, StringComparison.Ordinal);
        Assert.Contains($"| Ns.Clean | {MediumProject} | medium | 1 |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("S.Tests", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Not analysed", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ALargeRun_IsReportedWithItsTier()
    {
        const string Large = "tests/L.Tests/L.Tests.csproj";
        CscEvidenceIndex evidence = IndexWithTests(Large);

        string markdown = Build(evidence, Run(Large, "large"));

        Assert.Contains($"| Ns.Clean | {Large} | large | 1 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ARunListedTwice_AppearsOnce()
    {
        CscEvidenceIndex evidence = IndexWithTests(MediumProject);

        string markdown = Build(evidence, Run(MediumProject, "medium", "r1"), Run(MediumProject, "medium", "r2"));

        Assert.Contains("1 of 2 (50.0%)", markdown, StringComparison.Ordinal);
        Assert.Equal(2, markdown.Split("| Ns.Clean |").Length);
    }

    [Fact]
    public void ARunWithoutEvidence_GoesToNotAnalysed()
    {
        string markdown = Build(CscEvidenceIndex.Empty, Run(MediumProject, "medium"));

        Assert.Contains("No test class in a medium or large test project of this run.", markdown, StringComparison.Ordinal);
        Assert.Contains($"Not analysed (no compiler evidence): {MediumProject}", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ACompilationThatFailsToLoad_GoesToNotAnalysed_NextToAnAnalysedProject()
    {
        const string Broken = "tests/B.Tests/B.Tests.csproj";
        BuildEvidenceProject missingSource = EvidenceFactory.CompiledProject(_repo.Combine(Broken), "Missing.cs");
        CscEvidenceIndex evidence = CscEvidenceIndex.Build([EvidenceFactory.Record(missingSource, CompiledTests(MediumProject))]);

        string markdown = Build(evidence, Run(Broken, "medium"), Run(MediumProject, "medium"));

        Assert.Contains("1 of 2 (50.0%)", markdown, StringComparison.Ordinal);
        Assert.Contains($"Not analysed (no compiler evidence): {Broken}", markdown, StringComparison.Ordinal);
    }
}
