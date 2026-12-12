using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Sections 4 (metrics), 5 (change coupling) and 6 (structure) of <c>pack</c> (0005 R-002 items 4 to 6), the cut order across them, and the same bytes twice.
/// </summary>
public sealed class PackSectionsTests
{
    private const int Budget = 2000;

    private const string Coupling = "- App/Code.cs <-> App/Aaa.cs: 100% over 6 shared revisions\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Section(string text, string title)
    {
        string heading = "## " + title + "\n";
        int start = text.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, "no section " + title + " in:\n" + text);
        int next = text.IndexOf("\n## ", start + heading.Length - 1, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..(next + 1)];
    }

    // ---- section 4 ----

    [Fact]
    public async Task Metrics_AMethodAtTheWatchLineIsListedWithItsThresholdAndOneBelowIsNotAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        Assert.Equal(
            "## Metrics\n- M:NA.C.M(System.Boolean) (App): cyclomatic_complexity 12 / 15\n",
            Section(text, "Metrics"));
        Assert.DoesNotContain("NB.C", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metrics_SymbolsOutsideTheTouchedFilesAreNotListedAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        Assert.DoesNotContain("NFar", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metrics_TouchingTheOtherFileListsItsSymbolInsteadAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.FarPath);

        Assert.Equal(
            "## Metrics\n- M:NFar.C.M(System.Boolean) (App): cyclomatic_complexity 12 / 15\n",
            Section(text, "Metrics"));
        Assert.DoesNotContain("NA.C", text, StringComparison.Ordinal);
    }

    // ---- section 5 ----

    [Fact]
    public async Task Coupling_TheTouchedFileComesFirstInTheItemAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);
        await harness.InitGitAsync(changes: 5, Token);

        string code = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);
        string far = await harness.PackAsync(Budget, Token, PackSectionsHarness.FarPath);

        // The pair is stored as (Aaa.cs, Code.cs): the touched side is written first whichever it is.
        Assert.Equal("## Change coupling\n" + Coupling, Section(code, "Change coupling"));
        Assert.Equal("## Change coupling\n- App/Aaa.cs <-> App/Code.cs: 100% over 6 shared revisions\n", Section(far, "Change coupling"));
    }

    [Fact]
    public async Task Coupling_TooFewSharedCommitsGiveNoSectionAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);
        await harness.InitGitAsync(changes: 3, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        Assert.DoesNotContain("## Change coupling", text, StringComparison.Ordinal);
        Assert.DoesNotContain("git unavailable", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Coupling_AtTheMinimumOfFiveSharedRevisionsThePairIsListedAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);
        await harness.InitGitAsync(changes: 4, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        Assert.Equal("## Change coupling\n- App/Code.cs <-> App/Aaa.cs: 100% over 5 shared revisions\n", Section(text, "Change coupling"));
    }

    [Fact]
    public async Task Coupling_WithoutGitSaysGitUnavailableAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        Assert.Equal("## Change coupling\n- change coupling: git unavailable\n", Section(text, "Change coupling"));
    }

    [Fact]
    public async Task Coupling_ANamespaceArgumentHasNoFileAndSoNoSectionAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);
        await harness.InitGitAsync(changes: 5, Token);

        string text = await harness.PackAsync(Budget, Token, "NA");

        Assert.DoesNotContain("## Change coupling", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Structure", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Metrics", text, StringComparison.Ordinal);
    }

    // ---- section 6 ----

    [Fact]
    public async Task Structure_HasTheProjectLineOfTheTouchedProjectOnlyAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        string[] lines = Section(text, "Structure").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string project = Assert.Single(lines, line => line.StartsWith("- project ", StringComparison.Ordinal));
        Assert.Equal("- project App: Ca 0, Ce 1, I 1.00, D 0.00", project);
        Assert.DoesNotContain("project Lib", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Structure_HasAnLcom4LineForATypeDeclaredInTheTouchedFileOnlyAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        Assert.Contains("- type NL.Split: LCOM4 2 (2 methods, 2 fields)\n", Section(text, "Structure"), StringComparison.Ordinal);
        Assert.DoesNotContain("NFarSplit", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Structure_ATouchedTypeRankedPastTheTwentiethStillHasItsLcom4LineWhileCheckKeepsTheTopTwentyAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 22, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);
        Lcom4Calculator.Report check = Lcom4Calculator.Compute(harness.Loaded, Token);

        Assert.Contains("- type NL.Split: LCOM4 2 (2 methods, 2 fields)\n", Section(text, "Structure"), StringComparison.Ordinal);
        Assert.DoesNotContain("NFill", text, StringComparison.Ordinal);
        Assert.Equal(20, check.Types.Count);
        Assert.Equal(4, check.Trimmed);
        Assert.DoesNotContain(check.Types, t => t.FullName is "NL.Split");
    }

    [Fact]
    public async Task Structure_TwentyTwoTouchedTypesOverOneListTwentySortedThenAMoreLineAsLastAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 21, Token);

        string text = await harness.PackAsync(10000, Token, PackSectionsHarness.CodePath);

        string[] lines = Section(text, "Structure").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] typeLines = [.. lines.Where(line => line.StartsWith("- type ", StringComparison.Ordinal))];
        Assert.Equal(20, typeLines.Length);
        Assert.Equal(typeLines.Order(StringComparer.Ordinal), typeLines, StringComparer.Ordinal);
        Assert.Equal("- lcom4: 2 more types over 1 not listed", lines[^1]);
        Assert.Equal(1, lines.Count(line => line.StartsWith("- lcom4: ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Structure_TwentyTouchedTypesOverOneHaveNoMoreLineAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 19, Token);

        string text = await harness.PackAsync(10000, Token, PackSectionsHarness.CodePath);

        string structure = Section(text, "Structure");
        Assert.Equal(20, structure.Split('\n').Count(line => line.StartsWith("- type ", StringComparison.Ordinal)));
        Assert.DoesNotContain("- lcom4:", structure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Structure_ACohesiveOrStaticTypeHasNoLcom4LineBecauseTheCalculatorReportsOnlyTypesOverOneAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);

        string text = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        string structure = Section(text, "Structure");
        Assert.DoesNotContain("NL.Whole", structure, StringComparison.Ordinal);
        Assert.DoesNotContain("NL.Util", structure, StringComparison.Ordinal);
        Assert.DoesNotContain("NL.Uses", structure, StringComparison.Ordinal);
    }

    // ---- cut order and determinism ----

    [Fact]
    public async Task Cut_ATinyBudgetCutsFromSectionSixBackTowardsSectionOneAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);
        await harness.InitGitAsync(changes: 5, Token);
        string full = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);
        Assert.DoesNotContain("## Cut", full, StringComparison.Ordinal);

        string withoutStructure = await harness.PackAsync(CostBefore(full, "## Structure"), Token, PackSectionsHarness.CodePath);
        string metricsOnly = await harness.PackAsync(CostBefore(full, "## Change coupling"), Token, PackSectionsHarness.CodePath);
        string nothing = await harness.PackAsync(1, Token, PackSectionsHarness.CodePath);

        Assert.Contains("## Metrics\n", withoutStructure, StringComparison.Ordinal);
        Assert.Contains("## Change coupling\n", withoutStructure, StringComparison.Ordinal);
        Assert.DoesNotContain("## Structure\n", withoutStructure, StringComparison.Ordinal);
        Assert.Equal("## Cut\n- Structure: 2 (lcom4/NL.Split, project/App)\n", Section(withoutStructure, "Cut"));

        Assert.Contains("## Metrics\n", metricsOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("## Change coupling\n", metricsOnly, StringComparison.Ordinal);
        Assert.Equal("## Cut\n- Change coupling: 1 (coupling/App/Aaa.cs/App/Code.cs)\n- Structure: 2 (lcom4/NL.Split, project/App)\n", Section(metricsOnly, "Cut"));

        Assert.DoesNotContain("## Metrics\n", nothing, StringComparison.Ordinal);
        Assert.Equal(
            "## Cut\n- Rules: 1 (diagram)\n- Metrics: 1 (metric/App/M:NA.C.M(System.Boolean)/cyclomatic_complexity)\n- Change coupling: 1 (coupling/App/Aaa.cs/App/Code.cs)\n- Structure: 2 (lcom4/NL.Split, project/App)\n",
            Section(nothing, "Cut"));
    }

    [Fact]
    public async Task Pack_PrintsTheSameBytesTwiceAsync()
    {
        using PackSectionsHarness harness = await PackSectionsHarness.CreateAsync(fillerTypes: 0, touchedFillerTypes: 0, Token);
        await harness.InitGitAsync(changes: 5, Token);

        string first = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);
        string second = await harness.PackAsync(Budget, Token, PackSectionsHarness.CodePath);

        Assert.Equal(first, second);
    }

    // The tokens of every line of the pack body (the header excluded) before the line that starts with `heading`: the budget that keeps exactly those.
    private static int CostBefore(string text, string heading)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int cost = 0;
        foreach (string line in lines.Skip(1))
        {
            if (string.Equals(line, heading, StringComparison.Ordinal))
            {
                return cost;
            }

            cost += PackTokenCounter.EstimateTokens(line + "\n");
        }

        throw new InvalidOperationException("no " + heading + " in:\n" + text);
    }
}
