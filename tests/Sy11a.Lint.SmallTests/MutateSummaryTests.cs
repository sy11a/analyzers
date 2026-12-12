using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class MutateSummaryTests
{
    private const string Head = "0123456789abcdef0123456789abcdef01234567";
    private const string Base = "fedcba9876543210fedcba9876543210fedcba98";

    private static readonly string[] _fullFreshLines =
    [
        "## Mutation testing (report only)",
        "From sy11a-test mutate on 0123456789ab, base origin/master (fedcba987654).",
        "Survivors listed: 4. Survived mutants: 9 on 6 lines; dropped by the cap: 2; no fast test reaches: 1.",
        "| Production project | Tier | Mutants | Tested | Score |",
        "|---|---|---|---|---|",
        "| src/A/A.csproj | small | 42 | 36 | 83.3% |",
        "| src/B/B.csproj | medium | 7 | n/a | n/a |",
        "Top survivors:",
        "- src/A.cs:10 Arithmetic (CC 7)",
        "- src/B.cs:20 Equality (CC 3)",
        "- src/A.cs:5 Logical (CC 12)",
        "Details: artifacts/sy11a-test/mutate.json.",
    ];

    // The shape MutateOutput writes, with modules and properties the lint ignores.
    private static string Json(string head = Head, string baseJson = $"\"{Base}\"", string baseRefJson = "\"origin/master\"", string scoreJson = "0.8333", string testedJson = "36")
    {
        return $$"""
        {
          "head": "{{head}}",
          "base": {{baseJson}},
          "baseRef": {{baseRefJson}},
          "futureProperty": { "x": [1, 2] },
          "survivors": [
            { "file": "src/A.cs", "startLine": 10, "startColumn": 3, "endLine": 10, "endColumn": 9, "mutator": "Arithmetic", "originalText": "a + b", "replacement": "a - b", "methodComplexity": 7, "coveringTests": ["T1"] },
            { "file": "src/B.cs", "startLine": 20, "mutator": "Equality", "methodComplexity": 3 },
            { "file": "src/A.cs", "startLine": 5, "mutator": "Logical", "methodComplexity": 12 },
            { "file": "src/C.cs", "startLine": 1, "mutator": "Unary", "methodComplexity": 1 }
          ],
          "counts": { "survivedMutants": 9, "survivedLines": 6, "droppedByCap": 2, "noFastTest": 1, "other": 5 },
          "notes": ["a note"],
          "runs": [
            { "productionProject": "src/A/A.csproj", "tier": "small", "mutants": 42, "tested": {{testedJson}}, "score": {{scoreJson}}, "killed": 35 },
            { "productionProject": "src/B/B.csproj", "tier": "medium", "mutants": 7, "score": null }
          ],
          "modules": [ { "name": "m", "files": ["src/A.cs"] } ],
          "skippedLarge": []
        }
        """;
    }

    private static MutateSummary.Report Parsed(string json)
    {
        MutateSummary.ParseResult result = MutateSummary.TryParse(json);
        Assert.Null(result.Reason);
        return Assert.IsType<MutateSummary.Report>(result.Value);
    }

    private static string[] Lines(string text) => text.TrimEnd().Split('\n', StringSplitOptions.TrimEntries);

    [Fact]
    public void TryParse_FullOutput_ReadsEveryFieldAndIgnoresTheRest()
    {
        MutateSummary.Report report = Parsed(Json());

        Assert.Equal(Head, report.Head);
        Assert.Equal(Base, report.BaseSha);
        Assert.Equal("origin/master", report.BaseRef);
        Assert.Equal(4, report.Survivors.Count);
        Assert.Equal(new MutateSummary.Survivor("src/A.cs", 10, "Arithmetic", 7), report.Survivors[0]);
        Assert.Equal(new MutateSummary.Counts(9, 6, 2, 1), report.Counts);
        Assert.Equal(2, report.Runs.Count);
        Assert.Equal(new MutateSummary.Run("src/A/A.csproj", "small", 42, 36, 0.8333), report.Runs[0]);
    }

    [Fact]
    public void TryParse_EmptyText_ReportsEmptyFile()
    {
        MutateSummary.ParseResult result = MutateSummary.TryParse("  \n");

        Assert.Equal("empty file", result.Reason);
        Assert.Null(result.Value);
    }

    [Fact]
    public void TryParse_InvalidJson_ReasonIsOneLineWithoutTrailingPeriod()
    {
        MutateSummary.ParseResult result = MutateSummary.TryParse("{ \"head\": \n");

        Assert.Null(result.Value);
        string reason = Assert.IsType<string>(result.Reason);
        Assert.NotEmpty(reason);
        Assert.DoesNotContain('\n', reason);
        Assert.False(reason.EndsWith('.', StringComparison.Ordinal));
    }

    [Fact]
    public void TryParse_JsonNull_IsUnreadable()
    {
        MutateSummary.ParseResult result = MutateSummary.TryParse("null");

        Assert.Null(result.Value);
        Assert.Equal("empty JSON", result.Reason);
    }

    [Fact]
    public void TryParse_MissingHead_IsUnreadable()
    {
        MutateSummary.ParseResult result = MutateSummary.TryParse("""{ "survivors": [] }""");

        Assert.Null(result.Value);
        Assert.Equal("missing or empty `head`", result.Reason);
    }

    [Fact]
    public void TryParse_EmptyHead_IsUnreadable()
    {
        MutateSummary.ParseResult result = MutateSummary.TryParse("""{ "head": "" }""");

        Assert.Null(result.Value);
        Assert.Equal("missing or empty `head`", result.Reason);
    }

    [Fact]
    public void TryParse_NullBaseAndBaseRef_AreNull()
    {
        MutateSummary.Report report = Parsed(Json(baseJson: "null", baseRefJson: "null"));

        Assert.Null(report.BaseSha);
        Assert.Null(report.BaseRef);
    }

    [Fact]
    public void TryParse_NullRunScore_IsNull()
    {
        MutateSummary.Report report = Parsed(Json());

        Assert.Null(report.Runs[1].Score);
    }

    [Fact]
    public void Render_FreshHead_IsTheFullSection()
    {
        string text = MutateSummary.Render(Parsed(Json()), Head);

        Assert.Equal(_fullFreshLines, Lines(text));
    }

    [Fact]
    public void Render_FreshHeadWithoutBase_SaysNoBase()
    {
        string text = MutateSummary.Render(Parsed(Json(baseJson: "null", baseRefJson: "null")), Head);

        Assert.Equal("From sy11a-test mutate on 0123456789ab, no base.", Lines(text)[1]);
    }

    [Fact]
    public void Render_NoRuns_OmitsTheTable()
    {
        const string json = """{ "head": "abc", "survivors": [], "counts": {}, "runs": [] }""";

        string text = MutateSummary.Render(Parsed(json), "abc");

        Assert.Equal(
            [
                "## Mutation testing (report only)",
                "From sy11a-test mutate on abc, no base.",
                "Survivors listed: 0. Survived mutants: 0 on 0 lines; dropped by the cap: 0; no fast test reaches: 0.",
                "Details: artifacts/sy11a-test/mutate.json.",
            ],
            Lines(text));
    }

    [Fact]
    public void Render_NullScore_ShowsNotAvailable()
    {
        string text = MutateSummary.Render(Parsed(Json()), Head);

        Assert.Contains("| src/B/B.csproj | medium | 7 | n/a | n/a |", Lines(text), StringComparer.Ordinal);
    }

    [Fact]
    public void TryParse_RunWithoutTested_IsNull()
    {
        MutateSummary.Report report = Parsed(Json());

        Assert.Null(report.Runs[1].Tested);
    }

    [Fact]
    public void Render_RunWithoutTested_ShowsNotAvailableInTheTestedCell()
    {
        string text = MutateSummary.Render(Parsed(Json()), Head);

        Assert.Contains("| src/B/B.csproj | medium | 7 | n/a | n/a |", Lines(text), StringComparer.Ordinal);
    }

    [Fact]
    public void Render_ZeroTested_ShowsZeroNotNotAvailable()
    {
        string text = MutateSummary.Render(Parsed(Json(testedJson: "0")), Head);

        Assert.Contains("| src/A/A.csproj | small | 42 | 0 | 83.3% |", Lines(text), StringComparer.Ordinal);
    }

    [Fact]
    public void Render_ScoreIsPercentWithOneDecimal()
    {
        string text = MutateSummary.Render(Parsed(Json(scoreJson: "1")), Head);

        Assert.Contains("| src/A/A.csproj | small | 42 | 36 | 100.0% |", Lines(text), StringComparer.Ordinal);
    }

    [Fact]
    public void Render_MoreThanThreeSurvivors_ListsTheFirstThreeInFileOrder()
    {
        string[] lines = Lines(MutateSummary.Render(Parsed(Json()), Head));

        string[] bullets = [.. lines.Where(l => l.StartsWith("- ", StringComparison.Ordinal))];
        Assert.Equal(["- src/A.cs:10 Arithmetic (CC 7)", "- src/B.cs:20 Equality (CC 3)", "- src/A.cs:5 Logical (CC 12)"], bullets);
        Assert.DoesNotContain(lines, l => l.Contains("Unary", StringComparison.Ordinal));
    }

    [Fact]
    public void Render_NoSurvivors_OmitsTopSurvivors()
    {
        const string json = """{ "head": "abc", "survivors": [] }""";

        string text = MutateSummary.Render(Parsed(json), "abc");

        Assert.DoesNotContain("Top survivors:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_LastLineIsTheDetailsLineWithAPeriod()
    {
        string[] lines = Lines(MutateSummary.Render(Parsed(Json()), Head));

        Assert.Equal("Details: artifacts/sy11a-test/mutate.json.", lines[^1]);
    }

    [Fact]
    public void Render_OtherHead_IsOnlyTheStaleLineWithBothShas()
    {
        const string current = "aaaaaaaaaaaabbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        string text = MutateSummary.Render(Parsed(Json()), current);

        Assert.Equal(
            [
                "## Mutation testing (report only)",
                "Stale: from 0123456789ab, not the current HEAD aaaaaaaaaaaa; run sy11a-test mutate again.",
            ],
            Lines(text));
    }

    [Fact]
    public void Render_UnknownHead_SaysUnknown()
    {
        string text = MutateSummary.Render(Parsed(Json()), currentHeadSha: null);

        Assert.Equal(
            [
                "## Mutation testing (report only)",
                "Stale: from 0123456789ab, not the current HEAD (unknown); run sy11a-test mutate again.",
            ],
            Lines(text));
    }

    [Fact]
    public void Render_ShortSha_StaysWhole()
    {
        string text = MutateSummary.Render(Parsed("""{ "head": "abc123" }"""), "def");

        Assert.Equal("Stale: from abc123, not the current HEAD def; run sy11a-test mutate again.", Lines(text)[1]);
    }

    [Fact]
    public void RenderUnreadable_IsTheHeadingAndOneLine()
    {
        string text = MutateSummary.RenderUnreadable("empty file");

        Assert.Equal(
            [
                "## Mutation testing (report only)",
                "artifacts/sy11a-test/mutate.json is not readable: empty file.",
            ],
            Lines(text));
    }
}
