using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Catalog;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The cut order of the review pack (0005 R-004, R-002): the sections of <c>pack --diff</c> through the cut engine with a small budget.
/// The budget is a constant of the tool, so the document is rendered here with the real section builders and a budget summed from the token counter.
/// </summary>
public sealed class PackDiffCutTests
{
    private const string NamePrefix = "catalog/consolidate-duplicate/";

    private const string Header = "<!-- header -->";

    private static readonly string[] _suggestionNames =
    [
        NamePrefix + "structural-candidate/reuse/T:A/T:B",
        NamePrefix + "structural-candidate/reuse/T:Z/T:Y",
        NamePrefix + "type3-clone/clone/App/A.cs:1/App/B.cs:1",
        NamePrefix + "type3-clone/clone/App/C.cs:1/App/D.cs:1",
    ];

    private const string FirstClone = "- clone App/A.cs:1-9 ~ App/B.cs:1-9\n";

    private const string SecondClone = "- clone App/C.cs:1-9 ~ App/D.cs:1-9\n";

    private const string HighCandidate = "- Z ~ Y (App/Y.cs): 0.950\n";

    private const string LowCandidate = "- A ~ B (App/B.cs): 0.850\n";

    private const string CatalogHeading = "## Catalog suggestions\n";

    private const string FirstSuggestion = "- consolidate-duplicate: structural-candidate on reuse/T:A/T:B\n";

    // The catalog section as the review pack builds it, over the same clones and candidates as the advisory section; `withSuggestions` loads the shipped entries, whose
    // `consolidate-duplicate` answers every clone and candidate, and otherwise the catalog is empty and the section is the none item.
    private static PackDocument Document(bool withSuggestions = false)
    {
        IReadOnlyList<CatalogEntry> entries = [];
        if (withSuggestions)
        {
            CatalogLoadResult catalog = CatalogLoader.LoadEmbedded();
            Assert.Empty(catalog.Errors);
            entries = catalog.Entries;
        }

        // The clones come in reverse order and the low candidate before the high one: the section sorts them.
        CloneRow[] clones =
        [
            new("Type 3", 60, 9, "App/C.cs", 1, 9, "App/D.cs", 1, 9),
            new("Type 3", 60, 9, "App/A.cs", 1, 9, "App/B.cs", 1, 9),
        ];
        StructuralCandidate[] candidates =
        [
            new("T:A", "App/A.cs", "A", "T:B", "App/B.cs", "B", 0.85),
            new("T:Z", "App/Z.cs", "Z", "T:Y", "App/Y.cs", "Y", 0.95),
        ];
        using AdhocWorkspace workspace = new();
        ArchitectureManifest manifest = RulePassHarness.ParseManifest("version: 1\nrules: []\n");
        PackDiffInputs inputs = new(
            new TouchedSet([], []),
            manifest,
            new RuleEngine(manifest),
            clones,
            candidates,
            [],
            entries,
            new LoadedSolution(workspace.CurrentSolution, []),
            "main",
            "0123456789abcdef",
            ProfileMode: false,
            RepositoryRoot: "/work");
        return new PackDocument(
            Header,
            [
                new PackSection("Rules", [new PackItem("rule/1", "- r")]),
                new PackSection("Debt", [new PackItem("rule/2", "- d")]),
                AdvisorySectionBuilder.Build(clones, candidates, []),
                CatalogSuggestionsSectionBuilder.Build(inputs, TestContext.Current.CancellationToken),
            ]);
    }

    private static int Cost(string text) => PackTokenCounter.EstimateTokens(text);

    private static int BudgetThrough(params string[] texts) => texts.Sum(static text => Cost(text));

    [Fact]
    public void Render_KeepsRulesDebtAndTheClonesBeforeTheCandidatesAndCutsTheLowerCandidateThenTheCatalog()
    {
        int budget = BudgetThrough("## Rules\n", "- r\n", "## Debt\n", "- d\n", "## Advisory\n", FirstClone, SecondClone, HighCandidate);

        string text = PackRenderer.Render(Document(), budget);

        Assert.Equal(
            Header + "\n## Rules\n- r\n## Debt\n- d\n## Advisory\n" + FirstClone + SecondClone + HighCandidate
            + "## Cut\n- Advisory: 1 (reuse/T:A/T:B)\n- Catalog suggestions: 1 (catalog/none)\n",
            text);
    }

    [Fact]
    public void Render_CutsFromTheSecondCloneOnAndNeverBackFillsTheCatalog()
    {
        int budget = BudgetThrough("## Rules\n", "- r\n", "## Debt\n", "- d\n", "## Advisory\n", FirstClone);

        string text = PackRenderer.Render(Document(), budget);

        Assert.Equal(
            Header + "\n## Rules\n- r\n## Debt\n- d\n## Advisory\n" + FirstClone
            + "## Cut\n- Advisory: 3 (clone/App/C.cs:1/App/D.cs:1, reuse/T:A/T:B, reuse/T:Z/T:Y)\n- Catalog suggestions: 1 (catalog/none)\n",
            text);
        Assert.DoesNotContain(LowCandidate, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_CutsTheWholeAdvisorySectionWhenItsHeadingAndFirstItemDoNotFitAndKeepsRulesAndDebt()
    {
        int budget = BudgetThrough("## Rules\n", "- r\n", "## Debt\n", "- d\n");

        string text = PackRenderer.Render(Document(), budget);

        Assert.Equal(
            Header + "\n## Rules\n- r\n## Debt\n- d\n"
            + "## Cut\n- Advisory: 4 (clone/App/A.cs:1/App/B.cs:1, clone/App/C.cs:1/App/D.cs:1, reuse/T:Z/T:Y, ...)\n- Catalog suggestions: 1 (catalog/none)\n",
            text);
    }

    [Fact]
    public void Render_CutsTheCatalogFirstWhenOnlyItDoesNotFit()
    {
        int budget = BudgetThrough("## Rules\n", "- r\n", "## Debt\n", "- d\n", "## Advisory\n", FirstClone, SecondClone, HighCandidate, LowCandidate);

        string text = PackRenderer.Render(Document(), budget);

        Assert.EndsWith(LowCandidate + "## Cut\n- Catalog suggestions: 1 (catalog/none)\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Catalog suggestions", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_KeepsTheCatalogSuggestionsLastAndSortedByNameWhenTheyFit()
    {
        string text = PackRenderer.Render(Document(withSuggestions: true), 100_000);

        Assert.DoesNotContain("## Cut", text, StringComparison.Ordinal);
        string[] headings = [.. text.Split('\n').Where(static line => line.StartsWith("## ", StringComparison.Ordinal))];
        Assert.Equal<string>(["## Rules", "## Debt", "## Advisory", "## Catalog suggestions"], headings, StringComparer.Ordinal);
        Assert.EndsWith(
            CatalogHeading
            + FirstSuggestion
            + "- consolidate-duplicate: structural-candidate on reuse/T:Z/T:Y\n"
            + "- consolidate-duplicate: type3-clone on clone/App/A.cs:1/App/B.cs:1\n"
            + "- consolidate-duplicate: type3-clone on clone/App/C.cs:1/App/D.cs:1\n",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Render_CutsTheCatalogSuggestionsFromTheSecondOnAndNeverBackFillsThem()
    {
        int budget = BudgetThrough("## Rules\n", "- r\n", "## Debt\n", "- d\n", "## Advisory\n", FirstClone, SecondClone, HighCandidate, LowCandidate, CatalogHeading, FirstSuggestion);

        string text = PackRenderer.Render(Document(withSuggestions: true), budget);

        Assert.EndsWith(
            CatalogHeading + FirstSuggestion + "## Cut\n- Catalog suggestions: 3 (" + string.Join(", ", _suggestionNames.Skip(1)) + ")\n",
            text,
            StringComparison.Ordinal);
    }
}
