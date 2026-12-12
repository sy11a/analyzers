using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class ReportSectionsBuilderTests
{
    private static TrxTestResult Result(string name, double? seconds)
    {
        return new TrxTestResult(name, "Passed", Message: null, MethodKey: null)
        {
            Duration = seconds is double s ? TimeSpan.FromSeconds(s) : null,
        };
    }

    [Fact]
    public void Build_CountsEveryFirstRunRowPerTier_AndCarriesPathTierAndTimeout()
    {
        ProjectRun small = new("r1", "src/A.Tests/A.Tests.csproj", "small", TimeSpan.FromSeconds(12), [Result("S1", 6), Result("S2", seconds: null)]);
        ProjectRun medium = new("r2", "src/B.Tests/B.Tests.csproj", "medium", TimeSpan.FromSeconds(90), [Result("M1", 30)]);

        string markdown = Build([small, medium], "full");

        AssertHasLines(
            markdown,
            "Scope: the 2 test project(s) this full run executed.",
            "Not analysed (no compiler evidence): src/B.Tests/B.Tests.csproj",
            "| small | 2 | 66.7% | 70% |",
            "| medium | 1 | 33.3% | 20% |",
            "| large | 0 | 0.0% | 10% |",
            "| M1 | src/B.Tests/B.Tests.csproj | medium | 30.00 s |",
            "| S1 | src/A.Tests/A.Tests.csproj | small | 6.00 s |",
            "| src/A.Tests/A.Tests.csproj | small | 12.00 s | 20.0% |",
            "| src/B.Tests/B.Tests.csproj | medium | 90.00 s | 27.3% |");
        Assert.DoesNotContain("| S2 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ListsProjectRunsSlowestFirst_TiesOrdinalByPath()
    {
        ProjectRun[] runs =
        [
            new("r1", "src/b/B.csproj", "small", TimeSpan.FromSeconds(5), []),
            new("r2", "src/Z/Z.csproj", "small", TimeSpan.FromSeconds(20), []),
            new("r3", "src/a/A.csproj", "small", TimeSpan.FromSeconds(5), []),
            new("r4", "src/B/B.csproj", "small", TimeSpan.FromSeconds(5), []),
        ];

        string markdown = Build(runs, "full");

        string[] order = ["src/Z/Z.csproj", "src/B/B.csproj", "src/a/A.csproj", "src/b/B.csproj"];
        int[] positions = [.. order.Select(p => markdown.IndexOf($"| {p} | small |", StringComparison.Ordinal))];
        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);
    }

    [Fact]
    public void Build_ShowsARunOverItsTierLimit_AsMoreThanAHundredPercent_AndDashForAnUnknownTier()
    {
        ProjectRun over = new("r1", "src/A/A.csproj", "small", TimeSpan.FromSeconds(90), []);
        ProjectRun unknown = new("r2", "src/U/U.csproj", "huge", TimeSpan.FromSeconds(3), []);

        string markdown = Build([over, unknown], "full");

        Assert.Contains("| src/A/A.csproj | small | 90.00 s | 150.0% |", markdown, StringComparison.Ordinal);
        Assert.Contains("| src/U/U.csproj | huge | 3.00 s | - |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_AddsNothing_ForAProjectWithAnEmptyResultList()
    {
        ProjectRun empty = new("r", "src/A.Tests/A.Tests.csproj", "small", TimeSpan.Zero, []);

        string markdown = Build([empty], "affected");

        Assert.Contains("| small | 0 | - | 70% |", markdown, StringComparison.Ordinal);
        Assert.Contains("No test durations were recorded.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Small candidates", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_CarriesTheWallTimeOfTheRunToTheProjectRunsSection()
    {
        ProjectRun run = new("r1", "src/A/A.csproj", "small", TimeSpan.FromSeconds(5), []);

        string markdown = ReportSectionsBuilder.Build([run], "full", CscEvidenceIndex.Empty, "/repo", TestContext.Current.CancellationToken, TimeSpan.FromSeconds(7.25));

        Assert.Contains("Wall time of the run: 7.25 s.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Wall time", Build([run], "full"), StringComparison.Ordinal);
    }

    private static void AssertHasLines(string markdown, params string[] expected)
    {
        foreach (string line in expected)
        {
            Assert.Contains(line, markdown, StringComparison.Ordinal);
        }
    }

    private static string Build(IReadOnlyList<ProjectRun> runs, string mode)
        => ReportSectionsBuilder.Build(runs, mode, CscEvidenceIndex.Empty, "/repo", TestContext.Current.CancellationToken);
}
