using System.Globalization;
using System.Text;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Change coupling (0004 R-050, code-maat <c>coupling</c> defaults) over a git log text written by hand.
/// </summary>
public sealed class ChangeCouplingTests
{
    private static string Log(IEnumerable<string[]> commits)
    {
        StringBuilder log = new();
        int index = 0;
        foreach (string[] files in commits)
        {
            _ = log.Append("commit:").Append(index.ToString("x40", CultureInfo.InvariantCulture)).Append("\n\n");
            foreach (string file in files)
            {
                _ = log.Append("1\t0\t").Append(file).Append('\n');
            }

            _ = log.Append('\n');
            index++;
        }

        return log.ToString();
    }

    private static void AddPair(List<string[]> commits, string a, string b, int shared, int soloA = 0, int soloB = 0)
    {
        for (int i = 0; i < shared; i++)
        {
            commits.Add([a, b]);
        }

        for (int i = 0; i < soloA; i++)
        {
            commits.Add([a]);
        }

        for (int i = 0; i < soloB; i++)
        {
            commits.Add([b]);
        }
    }

    private static HashSet<string> Entities(IEnumerable<string[]> commits)
        => [with(global::System.StringComparer.Ordinal), .. commits.SelectMany(static c => c).Where(static p => p.EndsWith(".cs", StringComparison.Ordinal))];

    private static CouplingReport Compute(List<string[]> commits, IReadOnlySet<string>? allowed = null)
        => ChangeCouplingCalculator.Compute(Log(commits), Entities(commits), allowed);

    [Fact]
    public void Compute_TheDegreeIsTruncatedToAnIntegerAndTheNumbersAreTheRevisionsAndTheSharedOnes()
    {
        List<string[]> commits = [];
        AddPair(commits, "src/A.cs", "src/B.cs", shared: 5, soloA: 3);

        CouplingReport report = Compute(commits);

        Pair pair = Assert.Single(report.Pairs);
        Assert.Equal(new Pair("src/A.cs", "src/B.cs", Shared: 5, RevsA: 8, RevsB: 5, Degree: 76), pair);
        Assert.Equal(2, report.TotalEntities);
        Assert.False(report.GitUnavailable);
    }

    [Fact]
    public void Compute_ConstantsAreTheCodeMaatDefaults()
    {
        Assert.Equal((5, 5, 30, 100, 30), (
            ChangeCouplingCalculator.MinRevisions,
            ChangeCouplingCalculator.MinSharedRevisions,
            ChangeCouplingCalculator.MinCouplingPercent,
            ChangeCouplingCalculator.MaxCouplingPercent,
            ChangeCouplingCalculator.MaxChangesetSize));
    }

    [Fact]
    public void Compute_FewerThanFiveSharedRevisionsIsNotAPair()
    {
        List<string[]> commits = [];
        AddPair(commits, "A.cs", "B.cs", shared: 4);
        AddPair(commits, "C.cs", "D.cs", shared: 5);

        CouplingReport report = Compute(commits);

        Pair pair = Assert.Single(report.Pairs);
        Assert.Equal(("C.cs", "D.cs"), (pair.PathA, pair.PathB));
    }

    [Fact]
    public void Compute_AFileWithFewerThanFiveRevisionsIsNeverPartOfAPair()
    {
        List<string[]> commits = [];
        AddPair(commits, "A.cs", "B.cs", shared: 4, soloA: 1);

        CouplingReport report = Compute(commits);

        Assert.Empty(report.Pairs);
    }

    [Fact]
    public void Compute_ADegreeOfThirtyIsKeptAndOneOfTwentyNineIsNot()
    {
        List<string[]> commits = [];
        AddPair(commits, "A.cs", "B.cs", shared: 5, soloA: 23);
        AddPair(commits, "C.cs", "D.cs", shared: 5, soloA: 24);

        CouplingReport report = Compute(commits);

        Pair pair = Assert.Single(report.Pairs);
        Assert.Equal(("A.cs", "B.cs", 30), (pair.PathA, pair.PathB, pair.Degree));
    }

    [Fact]
    public void Compute_ACommitOfMoreThanThirtyFilesIsSkippedAndOneOfThirtyIsNot()
    {
        List<string[]> commits = [];
        AddPair(commits, "A.cs", "B.cs", shared: 5);
        commits.Add(["A.cs", "B.cs", .. Filler(28)]);
        commits.Add(["A.cs", "B.cs", .. Filler(29)]);
        commits.Add(["A.cs", "B.cs", .. Filler(40)]);

        CouplingReport report = Compute(commits);

        Pair pair = Assert.Single(report.Pairs);
        Assert.Equal((6, 6, 6, 100), (pair.Shared, pair.RevsA, pair.RevsB, pair.Degree));
    }

    [Fact]
    public void Compute_APathThatIsNotAnEntityCountsTowardTheChangesetSizeButNeverMakesAPair()
    {
        List<string[]> commits = [];
        for (int i = 0; i < 6; i++)
        {
            commits.Add(["A.cs", "B.cs", "docs/notes.md", "src/App.csproj"]);
        }

        CouplingReport report = ChangeCouplingCalculator.Compute(Log(commits), new HashSet<string>(StringComparer.Ordinal) { "A.cs", "B.cs" }, allowedEntityPaths: null);

        Pair pair = Assert.Single(report.Pairs);
        Assert.Equal(("A.cs", "B.cs"), (pair.PathA, pair.PathB));
        Assert.Equal(2, report.TotalEntities);
    }

    [Fact]
    public void Compute_PairsAreSortedByDegreeThenSharedThenPaths()
    {
        List<string[]> commits = [];
        AddPair(commits, "a1.cs", "a2.cs", shared: 5);
        AddPair(commits, "b1.cs", "b2.cs", shared: 6);
        AddPair(commits, "d1.cs", "d2.cs", shared: 5, soloA: 1);
        AddPair(commits, "c1.cs", "c2.cs", shared: 5, soloA: 1);

        CouplingReport report = Compute(commits);

        Assert.Equal(
            [("b1.cs", 100, 6), ("a1.cs", 100, 5), ("c1.cs", 90, 5), ("d1.cs", 90, 5)],
            report.Pairs.Select(p => (p.PathA, p.Degree, p.Shared)));
    }

    [Fact]
    public void Compute_OnlyTheFirstTwentyPairsAreKeptAndTheRestIsCounted()
    {
        List<string[]> commits = [];
        for (int i = 0; i < 23; i++)
        {
            string number = i.ToString("00", CultureInfo.InvariantCulture);
            AddPair(commits, "p" + number + "a.cs", "p" + number + "b.cs", shared: 5);
        }

        CouplingReport report = Compute(commits);

        Assert.Equal(20, report.Pairs.Count);
        Assert.Equal(3, report.Trimmed);
        Assert.Equal("p00a.cs", report.Pairs[0].PathA);
        Assert.Equal("p19a.cs", report.Pairs[^1].PathA);
    }

    [Fact]
    public void Compute_AffectedKeepsThePairsWithAtLeastOneSideInAnAffectedProject()
    {
        List<string[]> commits = [];
        AddPair(commits, "a1.cs", "a2.cs", shared: 5);
        AddPair(commits, "b1.cs", "b2.cs", shared: 5);
        AddPair(commits, "c1.cs", "c2.cs", shared: 5);

        CouplingReport report = Compute(commits, new HashSet<string>(StringComparer.Ordinal) { "a2.cs", "c1.cs" });

        Assert.Equal(["a1.cs", "c1.cs"], report.Pairs.Select(p => p.PathA), StringComparer.Ordinal);
    }

    [Fact]
    public void Compute_ALogWithNoTextMeansNoGit()
    {
        CouplingReport report = ChangeCouplingCalculator.Compute(string.Empty, new HashSet<string>(StringComparer.Ordinal), allowedEntityPaths: null);

        Assert.True(report.GitUnavailable);
        Assert.Empty(report.Pairs);
    }

    [Fact]
    public void Render_ShowsThePairsAndHowManyWereLeftOut()
    {
        List<string[]> commits = [];
        for (int i = 0; i < 22; i++)
        {
            string number = i.ToString("00", CultureInfo.InvariantCulture);
            AddPair(commits, "p" + number + "a.cs", "p" + number + "b.cs", shared: 5, soloA: 3);
        }

        CouplingReport report = Compute(commits);
        string markdown = ArchReportSections.RenderFull(moduleDiagram: null, [], new UseBasedMetrics.Report([], []), [], lcom4Trimmed: 0, report, report.GitUnavailable, notesHeadingAlreadyEmitted: false)
            .ReplaceLineEndings("\n");

        Assert.Contains("| p00a.cs | p00b.cs | 76% | 5 | 8 | 5 |\n", markdown, StringComparison.Ordinal);
        Assert.EndsWith("2 more\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_WithNoGitSaysSoInOneLine()
    {
        CouplingReport report = ChangeCouplingCalculator.Compute(string.Empty, new HashSet<string>(StringComparer.Ordinal), allowedEntityPaths: null);

        string markdown = ArchReportSections.RenderFull(moduleDiagram: null, [], new UseBasedMetrics.Report([], []), [], lcom4Trimmed: 0, report, report.GitUnavailable, notesHeadingAlreadyEmitted: false)
            .ReplaceLineEndings("\n");

        Assert.Contains("### Change coupling (code-maat)\nNo git repository or git history unavailable; change coupling skipped.\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Input_NeverTakesPathsUnderBinOrObjNorGeneratedFilesAsEntitiesAsync()
    {
        ProjectSpec project = new(
            "App",
            IsTest: false,
            [
                new SourceFile("Real.cs", "namespace Acme { public class Real { } }"),
                new SourceFile("bin/Debug/Built.cs", "namespace Acme { public class Built { } }"),
                new SourceFile("obj/Debug/Info.cs", "namespace Acme { public class Info { } }"),
                new SourceFile("Thing.g.cs", "namespace Acme { public class Thing { } }"),
                new SourceFile("Marked.cs", "// <auto-generated>\n// by a tool\n// </auto-generated>\nnamespace Acme { public class Marked { } }"),
            ]);
        using InMemorySolution solution = await InMemorySolution.CreateAsync([project], TestContext.Current.CancellationToken);

        ChangeCouplingInput input = ChangeCouplingInput.Build(solution.Loaded, RulePassHarness.RepositoryRoot);

        string entity = Assert.Single(input.Entities);
        Assert.EndsWith("/Real.cs", entity, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Input_EntitiesAreRelativeToTheRepositoryRootAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp("namespace Acme { public class Real { } }"), TestContext.Current.CancellationToken);

        ChangeCouplingInput input = ChangeCouplingInput.Build(solution.Loaded, RulePassHarness.RepositoryRoot + "/");

        string entity = Assert.Single(input.Entities);
        Assert.Equal("App/App.cs", entity);
        Assert.Equal("/work/App/App.csproj", input.PathToProjectPath[entity]);
    }

    [Fact]
    public async Task Input_ATreeOutsideTheRootIsNotAnEntityAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp("namespace Acme { public class Real { } }"), TestContext.Current.CancellationToken);

        ChangeCouplingInput inside = ChangeCouplingInput.Build(solution.Loaded, RulePassHarness.RepositoryRoot + "/App");
        ChangeCouplingInput outside = ChangeCouplingInput.Build(solution.Loaded, "/elsewhere");

        Assert.Equal("App.cs", Assert.Single(inside.Entities));
        Assert.Empty(outside.Entities);
        Assert.Empty(outside.PathToProjectPath);
    }

    [Fact]
    public async Task Input_AnEmptyRootThrowsAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp("namespace Acme { public class Real { } }"), TestContext.Current.CancellationToken);

        _ = Assert.Throws<ArgumentException>(() => ChangeCouplingInput.Build(solution.Loaded, string.Empty));
    }

    private static IEnumerable<string> Filler(int count)
        => Enumerable.Range(0, count).Select(static i => "docs/file" + i.ToString(CultureInfo.InvariantCulture) + ".md");
}
