using System.Globalization;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Catalog;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The review pack's "Catalog suggestions" section (0005 R-034, C2) in process: the real embedded entries over a small in-memory solution,
/// the touched set built by hand, and the advisory clones and candidates handed in.
/// </summary>
public sealed class CatalogSuggestionsSectionTests
{
    private const string RunMethod = "M:App.Heavy.Run(System.Boolean)";

    private const string UseMethod = "M:App.Heavy.Use";

    private const string HeavyType = "T:App.Heavy";

    private static readonly CloneRow[] _noClones = [];

    private static readonly StructuralCandidate[] _noCandidates = [];

    private static readonly CloneRow _clone = new("Type 3", 60, 9, "App/A.cs", 1, 9, "App/B.cs", 1, 9);

    private static readonly CloneRow _otherClone = new("Type 3", 60, 9, "App/C.cs", 1, 9, "App/D.cs", 1, 9);

    private static readonly StructuralCandidate _candidate = new("T:A", "App/A.cs", "A", "T:B", "App/B.cs", "B", 0.85);

    private static readonly StructuralCandidate _otherCandidate = new("T:Z", "App/Z.cs", "Z", "T:Y", "App/Y.cs", "Y", 0.95);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // `Run` has a cyclomatic complexity of 16 (limit 15); `Use` references 90 types, past the member limit of 35, and so does `Heavy`, past the type limit of 80.
    private static string Source()
    {
        string conditions = string.Concat(Enumerable.Repeat("            if (x) { }\n", 15));
        string types = string.Concat(Enumerable.Range(0, 90).Select(i => "    public class K" + Number(i) + " { }\n"));
        string locals = string.Concat(Enumerable.Range(0, 90).Select(i => "            K" + Number(i) + " v" + Number(i) + " = new K" + Number(i) + "();\n"));
        return "namespace App\n{\n"
            + "    public class Heavy\n    {\n"
            + "        public void Run(bool x)\n        {\n" + conditions + "        }\n\n"
            + "        public void Use()\n        {\n" + locals + "        }\n"
            + "    }\n"
            + types
            + "}\n";
    }

    private static string Number(int i) => i.ToString("00", CultureInfo.InvariantCulture);

    private static TouchedSet Touching(params string[] symbolIds)
        => symbolIds.Length is 0 ? new TouchedSet([], []) : new([new TouchedFile("App/App.cs", ["App"], ["App"], symbolIds, ["App.Heavy"])], []);

    private static IReadOnlyList<CatalogEntry> Shipped()
    {
        CatalogLoadResult result = CatalogLoader.LoadEmbedded();
        Assert.Empty(result.Errors);
        return result.Entries;
    }

    private static PackDiffInputs Inputs(InMemorySolution solution, TouchedSet touched, IReadOnlyList<CatalogEntry> entries, CloneRow[] clones, StructuralCandidate[] candidates)
    {
        ArchitectureManifest manifest = RulePassHarness.ParseManifest("version: 1\nrules: []\n");
        return new PackDiffInputs(touched, manifest, new RuleEngine(manifest), clones, candidates, [], entries, solution.Loaded, "main", "0123456789abcdef", ProfileMode: false, RepositoryRoot: "/work");
    }

    // The section as one `name = line` row per item, so that a test compares the names and the lines in one go.
    private static async Task<string[]> RowsAsync(string[] touched, IReadOnlyList<CatalogEntry>? entries = null, CloneRow[]? clones = null, StructuralCandidate[]? candidates = null)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(Source()), Token);
        PackDiffInputs inputs = Inputs(solution, Touching(touched), entries ?? Shipped(), clones ?? _noClones, candidates ?? _noCandidates);
        PackSection section = CatalogSuggestionsSectionBuilder.Build(inputs, Token);
        Assert.Equal("Catalog suggestions", section.Title);
        return [.. section.Items.Select(item => item.Name + " = " + item.Text)];
    }

    [Fact]
    public async Task Build_ATouchedMethodOverSya0101SuggestsExtractMethodAsync()
    {
        string[] rows = await RowsAsync([RunMethod]);

        Assert.Equal<string>(["catalog/extract-method/SYA0101/" + RunMethod + " (App) = - extract-method: SYA0101 on " + RunMethod + " (App)"], rows, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_AMethodOverSya0101ThatTheChangeDoesNotTouchSuggestsNothingAsync()
    {
        string[] rows = await RowsAsync([HeavyType]);

        Assert.DoesNotContain(rows, row => row.Contains("SYA0101", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_AnAdvisoryType3CloneSuggestsConsolidateDuplicateWithTheAdvisorySectionsCloneNameAsync()
    {
        string[] rows = await RowsAsync([], clones: [_clone]);

        Assert.Equal<string>(
            ["catalog/consolidate-duplicate/type3-clone/clone/App/A.cs:1/App/B.cs:1 = - consolidate-duplicate: type3-clone on clone/App/A.cs:1/App/B.cs:1"],
            rows,
            StringComparer.Ordinal);
        Assert.Equal("clone/App/A.cs:1/App/B.cs:1", AdvisorySectionBuilder.Build([_clone], [], []).Items[0].Name);
    }

    [Fact]
    public async Task Build_AStructuralCandidateSuggestsConsolidateDuplicateWithTheReuseNameAsync()
    {
        string[] rows = await RowsAsync([], candidates: [_candidate]);

        Assert.Equal<string>(
            ["catalog/consolidate-duplicate/structural-candidate/reuse/T:A/T:B = - consolidate-duplicate: structural-candidate on reuse/T:A/T:B"],
            rows,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_WithNoSmellItIsTheNoneItemAsync()
    {
        string[] rows = await RowsAsync([]);

        Assert.Equal<string>(["catalog/none = - no catalog entry applies"], rows, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_SortsTheItemsByNameAndTwoRunsGiveTheSameBytesAsync()
    {
        string[] first = await RowsAsync([RunMethod], clones: [_otherClone, _clone], candidates: [_otherCandidate, _candidate]);
        string[] second = await RowsAsync([RunMethod], clones: [_otherClone, _clone], candidates: [_otherCandidate, _candidate]);

        Assert.Equal(5, first.Length);
        Assert.Equal<string>([.. first.Order(StringComparer.Ordinal)], first, StringComparer.Ordinal);
        Assert.Equal<string>(first, second, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_TypeAndMemberCouplingOverTheLimitGiveOneSuggestionPerSymbolAndRuleAsync()
    {
        string[] memberOnly = await RowsAsync([UseMethod]);
        string[] both = await RowsAsync([HeavyType, UseMethod]);

        Assert.Equal<string>(["catalog/extract-class/SYA0103/" + UseMethod + " (App) = - extract-class: SYA0103 on " + UseMethod + " (App)"], memberOnly, StringComparer.Ordinal);
        Assert.Equal<string>(
            [
                "catalog/extract-class/SYA0103/" + UseMethod + " (App) = - extract-class: SYA0103 on " + UseMethod + " (App)",
                "catalog/extract-class/SYA0103/" + HeavyType + " (App) = - extract-class: SYA0103 on " + HeavyType + " (App)",
            ],
            both,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_ASya1201SmellIsNeverEvaluatedInTheReviewPackAsync()
    {
        const string yaml = "id: clones\nkind: refactoring\nsource:\n  name: A source\n  url: https://example.com/a\ntext:\n  why: Because.\n  do: Do it.\n  not: Not that.\nsmell:\n  - rule: SYA1201\noperation:\n  - worker: merge them\n";
        CatalogLoadResult loaded = CatalogLoader.Load([("clones.yaml", yaml)], ReadSchema());
        Assert.Empty(loaded.Errors);

        string[] rows = await RowsAsync([RunMethod, UseMethod], loaded.Entries, clones: [_clone]);

        Assert.Equal<string>(["catalog/none = - no catalog entry applies"], rows, StringComparer.Ordinal);
    }

    [Fact]
    public async Task BuildForPackDiff_PrintsTheCatalogSectionLastAndTheSameBytesTwiceAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(Source()), Token);
        PackDiffInputs inputs = Inputs(solution, Touching(RunMethod), Shipped(), [_clone], []);

        string first = PackOutput.BuildForPackDiff(inputs, Token);
        string second = PackOutput.BuildForPackDiff(inputs, Token);

        Assert.Equal(first, second);
        string[] lines = first.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal(
            [
                "## Catalog suggestions",
                "- consolidate-duplicate: type3-clone on clone/App/A.cs:1/App/B.cs:1",
                "- extract-method: SYA0101 on " + RunMethod + " (App)",
            ],
            lines[^3..]);
        Assert.DoesNotContain("catalog: not built", first, StringComparison.Ordinal);
    }

    private static string ReadSchema()
    {
        using Stream stream = typeof(CatalogLoader).Assembly.GetManifestResourceStream("Sy11a.Arch.Catalog.schema.json")
            ?? throw new InvalidOperationException("the embedded schema is missing");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
