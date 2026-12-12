using Sy11a.Arch.Cli;
using Sy11a.Gate;
using static Sy11a.Arch.Tests.RulePassHarness;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The rule passes that run on a loaded solution without MSBuild: SYA1003 (R-022), SYA1101 to SYA1103 (R-025), in memory (R-070).
/// </summary>
public sealed class RulePassTests
{
    private const string Contracts = "namespace Acme.Orders { public class OrderId { } }";

    private const string Shipping = "namespace Acme.Shipping { public class Label { public Acme.Orders.OrderId Id = new Acme.Orders.OrderId(); } }";

    private const string Orders = "namespace Acme.Orders { public class Order { public Acme.Shipping.Label Label = new Acme.Shipping.Label(); } }";

    // Acme.Src uses Acme.A only; Acme.B is declared and unused.
    private const string SrcUsingA =
        "namespace Acme.A { public class AType { } }\n"
        + "namespace Acme.B { public class BType { } }\n"
        + "namespace Acme.Src { public class C { public Acme.A.AType A = new Acme.A.AType(); } }\n";

    private const string SrcUsingNothing =
        "namespace Acme.A { public class AType { } }\n"
        + "namespace Acme.B { public class BType { } }\n"
        + "namespace Acme.Src { public class C { } }\n";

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
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string WithRule(bool debt, string targets = "[A, B]")
        => Yaml([.. _layers, "rules:", "  - from: Src", $"    to: {targets}", "    principle: p", .. debt ? (string[])["    debt: true", "    reason: \"r\""] : []]);

    private static Finding SingleOf(IReadOnlyList<Finding> findings, string ruleId)
    {
        Finding only = Assert.Single(findings);
        Assert.Equal(ruleId, only.RuleId);
        return only;
    }

    [Fact]
    public async Task Sya1003_ANamespaceSplitOverTwoProjectsThatCloseACycleIsOneFindingAsync()
    {
        IReadOnlyList<Finding> findings = await RunAsync(
            Yaml("version: 1", "rules: []"),
            [Project("Contracts", Contracts), Project("Shipping", Shipping, "Contracts"), Project("Orders", Orders, "Shipping", "Contracts")],
            Token);

        Finding cycle = Assert.Single(findings);
        Assert.Equal("SYA1003", cycle.RuleId);
        Assert.Equal(["Orders", "Shipping"], cycle.Projects);
        Assert.Contains("Acme.Orders", cycle.Message, StringComparison.Ordinal);
        Assert.Contains("Acme.Shipping", cycle.Message, StringComparison.Ordinal);
        Assert.EndsWith(".cs", cycle.Path, StringComparison.Ordinal);
        Assert.False(Path.IsPathRooted(cycle.Path), cycle.Path);
        Assert.True(cycle.StartLine > 0);
    }

    [Fact]
    public async Task Sya1003_ACycleInsideOneProjectIsLeftToTheAnalyzerAsync()
    {
        const string Source = "namespace A { public class X { public B.Y Y = new B.Y(); } }\nnamespace B { public class Y { public A.X X = new A.X(); } }";

        IReadOnlyList<Finding> findings = await RunAsync(Yaml("version: 1", "rules: []"), [Project("Src", Source)], Token);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task Sya1003_AnEdgeOfATestProjectDoesNotCloseACycleAsync()
    {
        ProjectSpec tests = new("Shipping", IsTest: true, [new SourceFile("Shipping.cs", Shipping)], ProjectReferences: ["Contracts"]);

        IReadOnlyList<Finding> findings = await RunAsync(
            Yaml("version: 1", "rules: []"),
            [Project("Contracts", Contracts), tests, Project("Orders", Orders, "Shipping", "Contracts")],
            Token);

        Assert.Empty(findings);
    }

    // Orders' second use of Shipping: a type of its own, so that a rule can allow it apart from Label.
    private const string ShippingWithStamp = Shipping + "\nnamespace Acme.Shipping { public class Stamp { } }";

    private const string OrdersWithStamp =
        "namespace Acme.Orders { public class Order { public Acme.Shipping.Label Label = new Acme.Shipping.Label(); public Acme.Shipping.Stamp Stamp = new Acme.Shipping.Stamp(); } }";

    private static string Rule(string from, string to, bool debt)
        => $"  - from: {from}\n    to: [\"{to}\"]\n    principle: p" + (debt ? "\n    debt: true\n    reason: \"r\"" : string.Empty);

    private static string CycleYaml(params string[] rules)
        => Yaml(["version: 1", "layers:", "  Orders:", "    namespaces: [\"Acme.Orders\"]", "  Shipping:", "    namespaces: [\"Acme.Shipping\"]", "sets:", "  LabelType:", "    allow: [\"T:Acme.Shipping.Label\"]", "  StampType:", "    allow: [\"T:Acme.Shipping.Stamp\"]", "rules:", .. rules]);

    private static ProjectSpec[] CycleProjects(string shipping, string orders)
        => [Project("Contracts", Contracts), Project("Shipping", shipping, "Contracts"), Project("Orders", orders, "Shipping", "Contracts")];

    [Theory]
    [InlineData(true, true, true, 0)]
    [InlineData(true, true, false, 1)]
    [InlineData(true, false, true, 1)]
    [InlineData(false, true, true, 1)]
    [InlineData(false, false, true, 1)]
    [InlineData(false, false, false, 1)]
    public async Task Sya1003_SkipDebtCoveredDropsAComponentOnlyWhenEveryInternalEdgeIsDebtAsync(bool shippingDebt, bool ordersDebt, bool skipDebtCovered, int expected)
    {
        string yaml = CycleYaml(Rule("Shipping", "Orders", shippingDebt), Rule("Orders", "Shipping", ordersDebt));

        IReadOnlyList<Finding> findings = await RunAsync(yaml, CycleProjects(Shipping, Orders), skipDebtCovered, Token);

        Assert.Equal(expected, findings.Count(f => f.RuleId is "SYA1003"));
    }

    [Theory]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    public async Task Sya1003_AnEdgeWithOneDebtOnlyUseAndOneOrdinaryUseIsNotCoveredByDebtAsync(bool labelDebt, bool stampDebt, int expected)
    {
        string yaml = CycleYaml(Rule("Shipping", "Orders", debt: true), Rule("Orders", "LabelType", labelDebt), Rule("Orders", "StampType", stampDebt));

        IReadOnlyList<Finding> findings = await RunAsync(yaml, CycleProjects(ShippingWithStamp, OrdersWithStamp), skipDebtCovered: true, Token);

        Assert.Equal(expected, findings.Count(f => f.RuleId is "SYA1003"));
    }

    [Fact]
    public async Task CycleEdges_RecordWhetherTheDecisionOfEachUseWasDebtOnlyAsync()
    {
        string yaml = CycleYaml(Rule("Shipping", "Orders", debt: true), Rule("Orders", "LabelType", debt: true), Rule("Orders", "StampType", debt: false));

        IReadOnlyList<ProjectEdgeUse> edges = await CycleEdgesAsync(yaml, CycleProjects(ShippingWithStamp, OrdersWithStamp), Token);

        Assert.Equal([true], DebtFlags(edges, "Acme.Shipping"));
        Assert.Equal([false, true], DebtFlags(edges, "Acme.Orders"));
    }

    private static bool[] DebtFlags(IReadOnlyList<ProjectEdgeUse> edges, string from)
        => [.. edges.Where(e => string.Equals(e.Edge.From, from, StringComparison.Ordinal)).Select(e => e.IsDebtOnly).Distinct().Order()];

    [Fact]
    public async Task Sya1101_APatternThatMatchesNoNamespaceIsFoundAtThePatternOfALayerAndOfAModuleAsync()
    {
        string yaml = Yaml(
            "version: 1",
            "modules:",
            "  Billing: [\"Acme.Biling.*\"]",
            "layers:",
            "  Domain:",
            "    namespaces: [\"Acme.Biling.Domain\"]",
            "rules: []");

        IReadOnlyList<Finding> findings = await RunAsync(yaml, [Project("Src", "namespace Acme.Billing.Domain { public class Order { } }")], Token);

        Assert.Equal(2, findings.Count);
        Finding layer = Assert.Single(findings, f => f.Message.Contains("layer 'Domain'", StringComparison.Ordinal));
        Finding module = Assert.Single(findings, f => f.Message.Contains("module 'Billing'", StringComparison.Ordinal));
        Assert.All(findings, f => Assert.Equal("SYA1101", f.RuleId));
        Assert.All(findings, f => Assert.Equal("architecture.yaml", f.Path));
        Assert.Equal(6, layer.StartLine);
        Assert.Contains("'Acme.Biling.Domain'", layer.Message, StringComparison.Ordinal);
        Assert.Equal(3, module.StartLine);
        Assert.Contains("'Acme.Biling.*'", module.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sya1101_ANamespaceThatIsDeclaredButHasNoUsesIsNotUnmatchedAsync()
    {
        string yaml = Yaml(
            "version: 1",
            "layers:",
            "  Empty:",
            "    namespaces: [\"Acme.Empty\"]",
            "  Hollow:",
            "    namespaces: [\"Acme.Hollow\"]",
            "rules: []");

        IReadOnlyList<Finding> findings = await RunAsync(yaml, [Project("Src", "namespace Acme.Empty { public class Marker { } }\nnamespace Acme.Hollow { }")], Token);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task Sya1101_TheGlobalPatternMatchesTypesDeclaredOutsideAnyNamespaceAsync()
    {
        string yaml = Yaml("version: 1", "layers:", "  Host:", "    namespaces: [\"<global>\"]", "rules: []");

        IReadOnlyList<Finding> withGlobalType = await RunAsync(yaml, [Project("Src", "public class Legacy { }")], Token);
        IReadOnlyList<Finding> withoutGlobalType = await RunAsync(yaml, [Project("Src", "namespace Acme.Only { public class Thing { } }")], Token);

        Assert.Empty(withGlobalType);
        Finding unmatched = Assert.Single(withoutGlobalType);
        Assert.Equal("SYA1101", unmatched.RuleId);
        Assert.Contains("'<global>'", unmatched.Message, StringComparison.Ordinal);
        Assert.Contains("layer 'Host'", unmatched.Message, StringComparison.Ordinal);
        Assert.Equal(4, unmatched.StartLine);
    }

    private static ProjectSpec WithGenerated(string name, string handWritten, string generated)
        => new(name, IsTest: false, [new SourceFile(name + ".cs", handWritten), new SourceFile("Generated.g.cs", "// <auto-generated/>\n" + generated)]);

    [Fact]
    public async Task Sya1101_ALayerOverAGeneratedOnlyNamespaceUnderTheAssemblyNameIsMatchedAsync()
    {
        string yaml = Yaml("version: 1", "layers:", "  Fleet:", "    namespaces: [\"Acme.Contracts.Fleet\"]", "rules: []");
        ProjectSpec project = WithGenerated(
            "Acme.Contracts",
            "namespace Acme.Contracts { public class Marker { } }",
            "namespace Acme.Contracts.Fleet { public class Ship { } }");

        IReadOnlyList<Finding> findings = await RunAsync(yaml, [project], Token);

        Assert.Empty(findings);
    }

    [Theory]
    [InlineData("System.Text.RegularExpressions.Generated", "'System.Text.RegularExpressions.Generated'")]
    [InlineData("Microsoft.CodeAnalysis", "'Microsoft.CodeAnalysis'")]
    [InlineData("<global>", "'<global>'")]
    public async Task Sya1101_ALayerOverASharedOrGlobalGeneratedNamespaceIsStillUnmatchedAsync(string pattern, string quoted)
    {
        string yaml = Yaml("version: 1", "layers:", "  Shared:", $"    namespaces: [\"{pattern}\"]", "rules: []");
        ProjectSpec project = WithGenerated(
            "Acme.Gen",
            "namespace Acme.Gen { public class Marker { } }",
            "namespace System.Text.RegularExpressions.Generated { public class RegexGen { } }\n"
            + "namespace Microsoft.CodeAnalysis { public class EmbeddedGen { } }\n"
            + "public class GlobalGen { }");

        IReadOnlyList<Finding> findings = await RunAsync(yaml, [project], Token);

        Finding unmatched = Assert.Single(findings);
        Assert.Equal("SYA1101", unmatched.RuleId);
        Assert.Contains(quoted, unmatched.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sya1102_ANonDebtRuleThatNoUseHitsIsFoundAtTheRuleAsync()
    {
        Finding dead = SingleOf(await RunAsync(WithRule(debt: false), [Project("Src", SrcUsingNothing)], Token), "SYA1102");

        Assert.Equal("architecture.yaml", dead.Path);
        Assert.Equal(10, dead.StartLine);
        Assert.Contains("rule from 'Src'", dead.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sya1102_ATargetOfAHitRuleThatAllowedNoUseIsFoundAtTheTargetAsync()
    {
        Finding dead = SingleOf(await RunAsync(WithRule(debt: false), [Project("Src", SrcUsingA)], Token), "SYA1102");

        Assert.Equal(11, dead.StartLine);
        Assert.Contains("target 'B'", dead.Message, StringComparison.Ordinal);
        Assert.Contains("rule from 'Src'", dead.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sya1102_ARuleWhoseEveryTargetIsUsedHasNoFindingAsync()
        => Assert.Empty(await RunAsync(WithRule(debt: false, targets: "[A]"), [Project("Src", SrcUsingA)], Token));

    [Fact]
    public async Task Sya1103_ADebtTargetThatNoUseHitsIsFoundAtTheTargetAndGetsNoSya1102Async()
    {
        Finding dead = SingleOf(await RunAsync(WithRule(debt: true), [Project("Src", SrcUsingA)], Token), "SYA1103");

        Assert.Equal("architecture.yaml", dead.Path);
        Assert.Equal(11, dead.StartLine);
        Assert.Contains("debt edge 'Src' -> 'B'", dead.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DebtRules_GetNoSya1102WhenNoUseHitsThemAtAllAsync()
    {
        IReadOnlyList<Finding> findings = await RunAsync(WithRule(debt: true), [Project("Src", SrcUsingNothing)], Token);

        Assert.Equal(2, findings.Count);
        Assert.All(findings, f => Assert.Equal("SYA1103", f.RuleId));
        Assert.DoesNotContain(findings, f => string.Equals(f.RuleId, "SYA1102", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Message.Contains("'A'", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Message.Contains("'B'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sya1103_ADebtTargetThatAUseHitsHasNoFindingAsync()
        => Assert.Empty(await RunAsync(WithRule(debt: true, targets: "[A]"), [Project("Src", SrcUsingA)], Token));

    [Fact]
    public void RuleInfo_Sya0107_CarriesTheOperatorApprovedText()
    {
        RuleInfo growth = Assert.Single(RuleInfoTable.Rules, r => r.Id is "SYA0107");
        Assert.Equal("a method over the complexity threshold got more complex than at the base ref", growth.Title);
        Assert.Equal("A method that is already over the threshold is debt the legacy code carries, not room to grow. Every branch added to it makes it harder to test and harder to split later, and its value at the base ref is the line a change must not cross.", growth.Why);
        Assert.Equal("put the new logic in a new method that stays within the threshold and call it, or simplify the method until its complexity is no higher than at the base ref. Lowering it is always allowed.", growth.Do);
        Assert.Equal("// Billing.Sync.Pull() had a cyclomatic complexity of 31 at the base ref (limit 15)\nif (order.IsRetry) { ... }   // added: now 32", growth.Not);
    }

    [Fact]
    public void RuleInfos_CarryTheApprovedTextForAllRules()
    {
        string[] ids = [.. RuleInfoTable.Rules.Select(r => r.Id)];

        Assert.Equal(["SYA0005", "SYA0101", "SYA0102", "SYA0103", "SYA0104", "SYA0107", "SYA1001", "SYA1002", "SYA1003", "SYA1004", "SYA1101", "SYA1102", "SYA1103", "SYA1201"], ids);
        Assert.All(RuleInfoTable.Rules, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Title), r.Id);
            Assert.False(string.IsNullOrWhiteSpace(r.Why), r.Id);
            Assert.False(string.IsNullOrWhiteSpace(r.Do), r.Id);
            Assert.False(string.IsNullOrWhiteSpace(r.Not), r.Id);
        });
        RuleInfo newDebtUse = Assert.Single(RuleInfoTable.Rules, r => r.Id is "SYA0005");
        Assert.Equal("a new use of a debt edge in a file that did not use it", newDebtUse.Title);
        Assert.Equal("A debt edge records a dependency the legacy code already has; it is not permission for new code. A file that starts using a debt edge spreads the debt the manifest was written to contain.", newDebtUse.Why);
        Assert.Equal("reach the target through what the file's layer may use, such as an abstraction the layer owns or a service an allowed layer exposes. If the dependency is intended, ask the operator to turn the edge into an ordinary rule in architecture.yaml.", newDebtUse.Do);
        RuleInfo debt = Assert.Single(RuleInfoTable.Rules, r => r.Id is "SYA1103");
        Assert.Equal("a `debt` edge that occurs in no project", debt.Title);
        Assert.Equal("A debt edge that occurs nowhere in the solution still permits the dependency, so it could come back without review.", debt.Why);
        RuleInfo clone = Assert.Single(RuleInfoTable.Rules, r => r.Id is "SYA1201");
        Assert.Equal("a new copy of existing code (Type 1/2 clone) in changed lines", clone.Title);
        Assert.Equal("A copy carries every bug of the original, and the next fix lands in only one of them. Review sees the new code on its own and cannot tell that it is a copy. Code that is only declarations (using directives and namespace headers, record and primary-constructor parameters, attributes, auto-properties, and table rows of literals and object creations) is not counted; it is listed in the --full report.", clone.Why);
        Assert.Equal("extract the shared code into one method or type that both places call, or delete the copy and call the original", clone.Do);
        Assert.Equal("// OrderTotals.Sum: the same 30 lines as InvoiceTotals.Sum, with the variables renamed", clone.Not);
    }
}
