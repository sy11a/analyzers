using Sy11a.Gate;
using static Sy11a.Arch.Tests.RulePassHarness;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The debt list of the <c>--full</c> report (0004 R-011): every <c>debt: true</c> target, its reason, and whether it still occurs (0003 R-040).
/// </summary>
public sealed class ArchDebtListTests
{
    // Src uses A only; B, C and D are declared and unused.
    private const string Source =
        "namespace Acme.A { public class AType { } }\n"
        + "namespace Acme.B { public class BType { } }\n"
        + "namespace Acme.C { public class CType { } }\n"
        + "namespace Acme.Src { public class User { public Acme.A.AType A = new Acme.A.AType(); } }\n";

    private static readonly string[] _layers =
    [
        "version: 1",
        "layers:",
        "  Src:",
        "    namespaces: [\"Acme.Src\"]",
        "  A:",
        "    namespaces: [\"Acme.A\"]",
        "  B:",
        "    namespaces: [\"Acme.B\"]",
        "  C:",
        "    namespaces: [\"Acme.C\"]",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The debt section of the --full report of Src under the layers and these rules, and the findings of the run.
    private static async Task<(string Debt, IReadOnlyList<Finding> Findings)> DebtAsync(params string[] rules)
    {
        (string sections, IReadOnlyList<Finding> findings) = await ReportHarness.FullAsync(Yaml([.. _layers, .. rules]), [Project("Src", Source)], string.Empty, Token);
        return (DebtSection(sections), findings);
    }

    private static string DebtSection(string sections)
    {
        int start = sections.IndexOf("### Debt edges", StringComparison.Ordinal);
        Assert.True(start >= 0, sections);
        int end = sections.IndexOf("\n### ", start + 1, StringComparison.Ordinal);
        return sections[start..(end < 0 ? sections.Length : end)].ReplaceLineEndings("\n");
    }

    [Fact]
    public async Task Debt_EveryDebtTargetIsListedWithItsReasonAndWhetherItStillOccursAsync()
    {
        (string debt, IReadOnlyList<Finding> findings) = await DebtAsync(
            "rules:",
            "  - from: Src",
            "    to: [B, A]",
            "    principle: p",
            "    debt: true",
            "    reason: \"moves to A later\"",
            "  - from: Src",
            "    to: [C]",
            "    principle: p",
            "    debt: true",
            "    reason: \"later\"");

        Assert.Contains("Src -> A", debt, StringComparison.Ordinal);
        Assert.Contains("Src -> B", debt, StringComparison.Ordinal);
        Assert.Contains("Src -> C", debt, StringComparison.Ordinal);
        string[] lines = debt.Split('\n');
        string a = Assert.Single(lines, l => l.Contains("Src -> A", StringComparison.Ordinal));
        string b = Assert.Single(lines, l => l.Contains("Src -> B", StringComparison.Ordinal));
        string c = Assert.Single(lines, l => l.Contains("Src -> C", StringComparison.Ordinal));
        Assert.Contains("moves to A later", a, StringComparison.Ordinal);
        Assert.Contains("still occurs", a, StringComparison.Ordinal);
        Assert.Contains("stale", b, StringComparison.Ordinal);
        Assert.Contains("later", c, StringComparison.Ordinal);
        Assert.Contains("stale", c, StringComparison.Ordinal);
        Assert.True(Array.IndexOf(lines, a) < Array.IndexOf(lines, b) && Array.IndexOf(lines, b) < Array.IndexOf(lines, c), debt);
        Assert.DoesNotContain(findings, f => f.RuleId is "SYA1102");
    }

    [Fact]
    public async Task Debt_StaleIsExactlyWhatSya1103ReportsAsync()
    {
        (string debt, IReadOnlyList<Finding> findings) = await DebtAsync(
            "rules:",
            "  - from: Src",
            "    to: [A, B, C]",
            "    principle: p",
            "    debt: true",
            "    reason: \"r\"");

        string[] lines = debt.Split('\n');
        Assert.Equal(2, findings.Count(f => f.RuleId is "SYA1103"));
        foreach (string target in new[] { "A", "B", "C" })
        {
            string line = Assert.Single(lines, l => l.Contains("Src -> " + target, StringComparison.Ordinal));
            bool listedStale = line.Contains("stale", StringComparison.Ordinal);
            bool reported = findings.Any(f => f.RuleId is "SYA1103" && f.Message.Contains("'Src' -> '" + target + "'", StringComparison.Ordinal));
            Assert.Equal(reported, listedStale);
            Assert.Equal(target is not "A", listedStale);
        }
    }

    [Fact]
    public async Task Debt_ADebtTargetThatIsHitIsStillOccursAndHasNoSya1103Async()
    {
        (string debt, IReadOnlyList<Finding> findings) = await DebtAsync(
            "rules:",
            "  - from: Src",
            "    to: [A]",
            "    principle: p",
            "    debt: true",
            "    reason: \"r\"");

        Assert.Contains("still occurs", debt, StringComparison.Ordinal);
        Assert.DoesNotContain("stale", debt, StringComparison.Ordinal);
        Assert.DoesNotContain(findings, f => f.RuleId is "SYA1103");
    }

    [Fact]
    public async Task Debt_NoDebtRulesIsOneLineSayingSoAsync()
    {
        (string debt, _) = await DebtAsync(
            "rules:",
            "  - from: Src",
            "    to: [A]",
            "    principle: p");

        string[] lines = [.. debt.Split('\n').Where(l => l.Length > 0).Skip(1)];
        string only = Assert.Single(lines);
        Assert.Contains("no debt", only, StringComparison.OrdinalIgnoreCase);
    }
}
