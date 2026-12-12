using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <c>init --workspace</c> on namespace cycles (0006 R-050a): profile mode records every cycle edge as a
/// <c>debt: true</c> rule; normal mode keeps refusing (0003 R-070).
/// </summary>
public sealed class InitDrafterProfileCycleTests
{
    // Two cycles (A <-> B and C -> D -> C) and one plain edge out of A. B, C and D have no other rule.
    private const string Source =
        "namespace E { public class Leaf { } }\n"
        + "namespace A { public class X { public B.Y Other; public E.Leaf Plain; } }\n"
        + "namespace B { public class Y { public A.X Other; } }\n"
        + "namespace C { public class P { public D.Q Next; } }\n"
        + "namespace D { public class Q { public C.P Next; } }";

    private const string Reason = "namespace cycle (init)";

    private static async Task<DraftOutcome.Ok> OkDraftAsync(InMemorySolution solution, bool profileMode)
        => Assert.IsType<DraftOutcome.Ok>(await InitDrafter.DraftAsync(solution.Loaded, profileMode, TestContext.Current.CancellationToken));

    private static string[] Projected(IEnumerable<RuleSpec> rules)
        => [.. rules.Select(r => r.From + " -> " + string.Join(',', r.To)).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Draft_ProfileModeRecordsEveryCycleEdgeAsADebtRuleAndKeepsThePlainEdgeAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(Source), TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await OkDraftAsync(solution, profileMode: true);

        RuleSpec[] debt = [.. ok.Draft.Rules.Where(r => r.Debt)];
        Assert.Equal(["A -> B", "B -> A", "C -> D", "D -> C"], Projected(debt));
        Assert.All(debt, r => Assert.Equal(Reason, r.Reason, StringComparer.Ordinal));
        Assert.Equal(["A -> E"], Projected(ok.Draft.Rules.Where(r => !r.Debt)));
        Assert.Equal(["A → B → A", "C → D → C"], ok.Draft.CycleMessages);
    }

    [Fact]
    public async Task Draft_ProfileModeYamlHoldsTheDebtRulesIsByteIdenticalOnASecondRunAndParsesAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(Source), TestContext.Current.CancellationToken);

        DraftOutcome.Ok first = await OkDraftAsync(solution, profileMode: true);
        DraftOutcome.Ok second = await OkDraftAsync(solution, profileMode: true);

        string yaml = InitYamlWriter.Write(first.Draft);
        Assert.Equal(yaml, InitYamlWriter.Write(second.Draft), StringComparer.Ordinal);
        string[] lines = yaml.Split('\n');
        Assert.Equal(4, lines.Count(l => l is "    debt: true"));
        Assert.Equal(4, lines.Count(l => l.StartsWith("    reason: ", StringComparison.Ordinal) && l.Contains(Reason, StringComparison.Ordinal)));
        // Same `from`: the ordinary rule comes before the debt rule (A has the plain edge to E and the cycle edge to B).
        string[] rulesOfA = [.. yaml.Split("  - from: ", StringSplitOptions.None).Skip(1).Where(r => r.StartsWith("\"A\"", StringComparison.Ordinal) || r.StartsWith("A\n", StringComparison.Ordinal))];
        Assert.Equal([false, true], rulesOfA.Select(r => r.Contains("    debt: true\n", StringComparison.Ordinal)));
        ManifestParseResult parsed = ManifestParser.Parse("<draft>", SourceText.From(yaml));
        Assert.True(parsed.Success, string.Join("; ", parsed.Problems.Select(p => p.Message)));
        Assert.Empty(parsed.Problems);
    }

    [Fact]
    public async Task SelfCheck_ProfileModePassesTheCycleDraftAndNormalModeRunsNoAnalyzerPassAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(Source), TestContext.Current.CancellationToken);
        DraftOutcome.Ok ok = await OkDraftAsync(solution, profileMode: true);

        IReadOnlyList<string> profile = await InitSelfCheck.CheckAsync(solution.Loaded, ok.Draft, ok.Uses, profileMode: true, TestContext.Current.CancellationToken);
        IReadOnlyList<string> normal = await InitSelfCheck.CheckAsync(solution.Loaded, ok.Draft, ok.Uses, profileMode: false, TestContext.Current.CancellationToken);

        Assert.Empty(profile);
        // 0003 R-070: normal mode does what it did before the analyzer pass existed, so its self-check result is empty.
        Assert.Empty(normal);
    }

    [Fact]
    public async Task Draft_NormalModeStillRefusesTwoCyclesWithTheSameMessagesAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(Source), TestContext.Current.CancellationToken);

        DraftOutcome outcome = await InitDrafter.DraftAsync(solution.Loaded, profileMode: false, TestContext.Current.CancellationToken);

        Assert.Equal(["A → B → A", "C → D → C"], Assert.IsType<DraftOutcome.CycleFailure>(outcome).Messages);
    }

    [Fact]
    public async Task Draft_ProfileModeOnASolutionWithoutCyclesDraftsLikeNormalModeAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            InMemorySolution.SingleApp("namespace E { public class Leaf { } }\nnamespace A { public class X { public E.Leaf Plain; } }"),
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok profile = await OkDraftAsync(solution, profileMode: true);
        DraftOutcome.Ok normal = await OkDraftAsync(solution, profileMode: false);

        Assert.Equal(InitYamlWriter.Write(normal.Draft), InitYamlWriter.Write(profile.Draft), StringComparer.Ordinal);
        Assert.DoesNotContain(profile.Draft.Rules, r => r.Debt);
    }
}
