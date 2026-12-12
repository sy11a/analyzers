using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// <c>RuleEngine.Decide</c> directly: the decision for one use (S, symbol, T), 0003 R-002 to R-005.
/// </summary>
public sealed class RuleEngineTests
{
    private static readonly string[] _definitions =
    [
        "version: 1",
        "modules:",
        "  Billing: [\"Acme.Billing.*\"]",
        "  Shipping: [\"Acme.Shipping.*\"]",
        "layers:",
        "  Src:",
        "    namespaces: [\"Acme.Src\"]",
        "  Lay:",
        "    namespaces: [\"Acme.Lay.*\"]",
        "  Den:",
        "    namespaces: [\"Acme.Den\"]",
        "    deny: [\"T:Acme.Db.Secret\", \"N:Acme.Forbidden.*\"]",
        "sets:",
        "  pers:",
        "    allow: [\"N:Acme.Db\", \"T:Acme.Ext.Context\"]",
        "  bad:",
        "    allow: [\"N:Acme.Db.*\"]",
        "    deny: [\"T:Acme.Db.Secret\", \"M:Acme.Db.Gate.Open(System.Int32)\", \"P:Acme.Db.Gate.Key\", \"F:Acme.Db.Gate.Raw\", \"E:Acme.Db.Gate.Changed\", \"N:Acme.Db.Hidden\"]",
        "  ext:",
        "    allow: [\"N:Db\"]",
        "    deny: [\"M:Db.Gate.Twice(System.String)\", \"M:Db.Gate.Id``1(``0)\"]",
    ];

    public static TheoryData<string, string, string, string, bool> Targets { get; } = new()
    {
        { "Src", "Lay", "Acme.Src", "Acme.Lay.Core", true },
        { "Src", "Lay", "Acme.Src", "Acme.Other", false },
        { "Src", "Billing", "Acme.Src", "Acme.Billing.Core", true },
        { "Src", "Billing", "Acme.Src", "Acme.Shipping.Core", false },
        { "Src", "pers", "Acme.Src", "Acme.Db", true },
        { "Src", "pers", "Acme.Src", "Acme.Other", false },
        { "Src", "\"@dotnet-core\"", "Acme.Src", "System.Text", true },
        { "Src", "\"@dotnet-core\"", "Acme.Src", "System.IO", false },
        { "Src", "\"N:Acme.Pat.*\"", "Acme.Src", "Acme.Pat.Deep", true },
        { "Src", "\"N:Acme.Pat.*\"", "Acme.Src", "Acme.Other", false },
        { "Billing", "\"[Module]\"", "Acme.Billing.Core", "Acme.Billing.Api", true },
        { "Billing", "\"[Module]\"", "Acme.Billing.Core", "Acme.Shipping.Api", false },
        { "Billing", "\"[Other]\"", "Acme.Billing.Core", "Acme.Shipping.Api", true },
        { "Billing", "\"[Other]\"", "Acme.Billing.Core", "Acme.Billing.Api", false },
        { "Billing", "\"[Other]\"", "Acme.Billing.Core", "Acme.Nobody", false },
    };

    public static TheoryData<string, string, string, string> Denied { get; } = new()
    {
        { "Acme.Db", "T:Acme.Db.Secret", "T:Acme.Db.Secret", "T:Acme.Db.Secret" },
        { "Acme.Db", "M:Acme.Db.Secret.Go", "T:Acme.Db.Secret", "T:Acme.Db.Secret" },
        { "Acme.Db", "T:Acme.Db.Secret.Inner", "T:Acme.Db.Secret.Inner;T:Acme.Db.Secret", "T:Acme.Db.Secret" },
        { "Acme.Db", "M:Acme.Db.Gate.Open(System.Int32)", "T:Acme.Db.Gate", "M:Acme.Db.Gate.Open(System.Int32)" },
        { "Acme.Db", "P:Acme.Db.Gate.Key", "T:Acme.Db.Gate", "P:Acme.Db.Gate.Key" },
        { "Acme.Db", "F:Acme.Db.Gate.Raw", "T:Acme.Db.Gate", "F:Acme.Db.Gate.Raw" },
        { "Acme.Db", "E:Acme.Db.Gate.Changed", "T:Acme.Db.Gate", "E:Acme.Db.Gate.Changed" },
        { "Acme.Db.Hidden", "T:Acme.Db.Hidden.Thing", "T:Acme.Db.Hidden.Thing", "N:Acme.Db.Hidden" },
    };

    public static TheoryData<string, string, string> NotDenied { get; } = new()
    {
        { "Acme.Db", "M:Acme.Db.Gate.Open(System.String)", "T:Acme.Db.Gate" },
        { "Acme.Db", "M:Acme.Db.Gate.Close", "T:Acme.Db.Gate" },
        { "Acme.Db", "P:Acme.Db.Gate.Other", "T:Acme.Db.Gate" },
        { "Acme.Db", "F:Acme.Db.Gate.Other", "T:Acme.Db.Gate" },
        { "Acme.Db", "E:Acme.Db.Gate.Other", "T:Acme.Db.Gate" },
        { "Acme.Db", "T:Acme.Db.SecretKeeper", "T:Acme.Db.SecretKeeper" },
        { "Acme.Db.Hid", "T:Acme.Db.Hid.Thing", "T:Acme.Db.Hid.Thing" },
    };

    private static ArchitectureManifest ParseManifest(string yaml)
    {
        ManifestParseResult result = ManifestParser.Parse(RepoManifestPath, SourceText.From(yaml));
        Assert.True(result.Success, string.Join("; ", result.Problems.Select(p => p.Message)));
        return result.Manifest!;
    }

    private static RuleEngine Engine(params string[] rules)
        => new(ParseManifest(Lines([.. _definitions, .. rules.Length is 0 ? ["rules: []"] : (string[])["rules:", .. rules]])));

    private static string[] Rule(string from, string to, string principle = "p", bool debt = false)
    {
        string[] rule = [$"  - from: {from}", $"    to: [{to}]", $"    principle: {principle}"];
        return debt ? [.. rule, "    debt: true", "    reason: \"r\""] : rule;
    }

    private static RuleEngine EngineOf(params string[][] rules) => Engine([.. rules.SelectMany(r => r)]);

    private static UsedSymbol Used(string ns, string id, string? containing = null)
        => new(ns, id, [.. (containing ?? id).Split(';')]);

    private static UsedSymbol TypeIn(string ns) => Used(ns, "T:" + ns + ".X");

    [Fact]
    public void ANamespace_MayAlwaysUseItself()
    {
        RuleEngine engine = Engine();

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Src"));

        Assert.Equal(UseDecisionKind.Allowed, decision.Kind);
    }

    [Fact]
    public void TheGlobalNamespace_MayUseItself()
    {
        RuleEngine engine = Engine();

        Assert.Equal(UseDecisionKind.Allowed, engine.Decide(string.Empty, Used(string.Empty, "T:X")).Kind);
    }

    [Fact]
    public void ASameNamespaceUse_IsAllowedEvenWhenADenyWouldMatch()
    {
        RuleEngine engine = EngineOf(Rule("Src", "bad"));

        UseDecision decision = engine.Decide("Acme.Db", Used("Acme.Db", "T:Acme.Db.Secret"));

        Assert.Equal(UseDecisionKind.Allowed, decision.Kind);
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void EachTargetKind_AllowsItsOwnAndOnlyItsOwn(string from, string target, string source, string targetNamespace, bool allowed)
    {
        RuleEngine engine = EngineOf(Rule(from, target));

        UseDecision decision = engine.Decide(source, TypeIn(targetNamespace));

        Assert.Equal(allowed ? UseDecisionKind.Allowed : UseDecisionKind.NotAllowed, decision.Kind);
    }

    [Fact]
    public void ASetTypeEntry_AllowsTheTypeItsMembersAndItsNestedTypes()
    {
        RuleEngine engine = EngineOf(Rule("Src", "pers"));

        Assert.Equal(UseDecisionKind.Allowed, engine.Decide("Acme.Src", Used("Acme.Ext", "T:Acme.Ext.Context")).Kind);
        Assert.Equal(UseDecisionKind.Allowed, engine.Decide("Acme.Src", Used("Acme.Ext", "M:Acme.Ext.Context.Run", "T:Acme.Ext.Context")).Kind);
        Assert.Equal(
            UseDecisionKind.Allowed,
            engine.Decide("Acme.Src", Used("Acme.Ext", "T:Acme.Ext.Context.Inner", "T:Acme.Ext.Context.Inner;T:Acme.Ext.Context")).Kind);
    }

    [Fact]
    public void ASetTypeEntry_DoesNotAllowAnotherTypeOfTheSameNamespace()
    {
        RuleEngine engine = EngineOf(Rule("Src", "pers"));

        Assert.Equal(UseDecisionKind.NotAllowed, engine.Decide("Acme.Src", Used("Acme.Ext", "T:Acme.Ext.Other")).Kind);
        Assert.Equal(UseDecisionKind.NotAllowed, engine.Decide("Acme.Src", Used("Acme.Ext", "M:Acme.Ext.Other.Run", "T:Acme.Ext.Other")).Kind);
    }

    [Fact]
    public void AModulePlaceholder_NeedsTheSourceToBeInAModule()
    {
        RuleEngine engine = EngineOf(Rule("Src", "\"[Module]\""));

        Assert.Equal(UseDecisionKind.NotAllowed, engine.Decide("Acme.Src", TypeIn("Acme.Billing.Api")).Kind);
    }

    [Theory]
    [MemberData(nameof(Denied))]
    public void ASetDeny_BeatsTheAllowThatWouldOtherwiseApply(string targetNamespace, string id, string containing, string denyId)
    {
        RuleEngine engine = EngineOf(Rule("Src", "bad", "layered"));

        UseDecision decision = engine.Decide("Acme.Src", Used(targetNamespace, id, containing));

        Assert.Equal(UseDecisionKind.Denied, decision.Kind);
        Assert.Equal(denyId, decision.DenyId, StringComparer.Ordinal);
        Assert.Equal("set 'bad'", decision.Source, StringComparer.Ordinal);
        Assert.Equal("layered", decision.Principle, StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(NotDenied))]
    public void ADenyIdThatDoesNotMatchExactly_DoesNotDeny(string targetNamespace, string id, string containing)
    {
        RuleEngine engine = EngineOf(Rule("Src", "bad"));

        UseDecision decision = engine.Decide("Acme.Src", Used(targetNamespace, id, containing));

        Assert.Equal(UseDecisionKind.Allowed, decision.Kind);
    }

    [Fact]
    public void ASetThatNoApplicableRuleNames_DeniesNothing()
    {
        RuleEngine engine = EngineOf(Rule("Src", "Lay, pers"));

        UseDecision decision = engine.Decide("Acme.Src", Used("Acme.Lay.Db", "T:Acme.Db.Secret"));

        Assert.Equal(UseDecisionKind.Allowed, decision.Kind);
    }

    [Fact]
    public void ALayerDeny_IsReportedAsTheLayersOwn()
    {
        RuleEngine engine = EngineOf(Rule("Den", "\"N:Acme.Db.*\", \"N:Acme.Forbidden.*\"", "layered"));

        UseDecision byType = engine.Decide("Acme.Den", Used("Acme.Db", "T:Acme.Db.Secret"));
        UseDecision byNamespace = engine.Decide("Acme.Den", TypeIn("Acme.Forbidden.Deep"));

        Assert.Equal(UseDecisionKind.Denied, byType.Kind);
        Assert.Equal("layer 'Den'", byType.Source, StringComparer.Ordinal);
        Assert.Equal("layer-deny", byType.Principle, StringComparer.Ordinal);
        Assert.Equal("T:Acme.Db.Secret", byType.DenyId, StringComparer.Ordinal);
        Assert.Equal(UseDecisionKind.Denied, byNamespace.Kind);
        Assert.Equal("N:Acme.Forbidden.*", byNamespace.DenyId, StringComparer.Ordinal);
        Assert.Equal("layer-deny", byNamespace.Principle, StringComparer.Ordinal);
    }

    [Fact]
    public void ALayerDeny_DoesNotApplyToAnotherLayer()
    {
        RuleEngine engine = EngineOf(Rule("Src", "\"N:Acme.Db.*\""));

        Assert.Equal(UseDecisionKind.Allowed, engine.Decide("Acme.Src", Used("Acme.Db", "T:Acme.Db.Secret")).Kind);
    }

    [Theory]
    [InlineData("System", "T:System.Console", "T:System.Console", "T:System.Console")]
    [InlineData("System", "M:System.Console.WriteLine", "T:System.Console", "T:System.Console")]
    [InlineData("System", "P:System.DateTime.UtcNow", "T:System.DateTime", "P:System.DateTime.UtcNow")]
    [InlineData("System", "M:System.Guid.NewGuid", "T:System.Guid", "M:System.Guid.NewGuid")]
    [InlineData("System.Threading", "T:System.Threading.Thread", "T:System.Threading.Thread", "T:System.Threading.Thread")]
    public void APackagedSetDeny_IsReportedAsTheSetByName(string targetNamespace, string id, string containing, string denyId)
    {
        RuleEngine engine = EngineOf(Rule("Src", "\"@dotnet-core\"", "pure-domain"));

        UseDecision decision = engine.Decide("Acme.Src", Used(targetNamespace, id, containing));

        Assert.Equal(UseDecisionKind.Denied, decision.Kind);
        Assert.Equal(denyId, decision.DenyId, StringComparer.Ordinal);
        Assert.Equal("@dotnet-core", decision.Source, StringComparer.Ordinal);
        Assert.Equal("pure-domain", decision.Principle, StringComparer.Ordinal);
    }

    [Fact]
    public void APackagedSet_StillAllowsWhatItDoesNotDeny()
    {
        RuleEngine engine = EngineOf(Rule("Src", "\"@dotnet-core\""));

        Assert.Equal(UseDecisionKind.Allowed, engine.Decide("Acme.Src", Used("System", "P:System.DateTime.Ticks", "T:System.DateTime")).Kind);
    }

    [Fact]
    public void AnExtensionMethod_IsDeniedByItsDefinition()
    {
        UsedSymbol used = UsedFromInvocation("\"a\".Twice()");
        RuleEngine engine = EngineOf(Rule("Src", "ext"));

        UseDecision decision = engine.Decide("Acme.Src", used);

        Assert.Equal("M:Db.Gate.Twice(System.String)", used.DocumentationId, StringComparer.Ordinal);
        Assert.Equal(UseDecisionKind.Denied, decision.Kind);
        Assert.Equal("M:Db.Gate.Twice(System.String)", decision.DenyId, StringComparer.Ordinal);
    }

    [Fact]
    public void AConstructedGenericMethod_IsDeniedByItsOriginalDefinition()
    {
        UsedSymbol used = UsedFromInvocation("Gate.Id(1)");
        RuleEngine engine = EngineOf(Rule("Src", "ext"));

        UseDecision decision = engine.Decide("Acme.Src", used);

        Assert.Equal("M:Db.Gate.Id``1(``0)", used.DocumentationId, StringComparer.Ordinal);
        Assert.Equal(UseDecisionKind.Denied, decision.Kind);
        Assert.Equal("M:Db.Gate.Id``1(``0)", decision.DenyId, StringComparer.Ordinal);
    }

    [Fact]
    public void AStarRule_AppliesToEveryNamespace()
    {
        RuleEngine engine = EngineOf(Rule("\"*\"", "\"N:System\"", "base"));

        UseDecision allowed = engine.Decide("Any.Where", TypeIn("System"));
        UseDecision refused = engine.Decide("Any.Where", TypeIn("Acme.Other"));

        Assert.Equal(UseDecisionKind.Allowed, allowed.Kind);
        Assert.Equal(UseDecisionKind.NotAllowed, refused.Kind);
        Assert.Equal(["base"], refused.Principles);
    }

    [Fact]
    public void WithoutAnApplicableRule_TheUseIsNotAllowedAndNoPrincipleIsListed()
    {
        RuleEngine engine = EngineOf(Rule("Lay", "Src"));

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"));

        Assert.Equal(UseDecisionKind.NotAllowed, decision.Kind);
        Assert.Empty(decision.Principles);
    }

    [Fact]
    public void ThePrinciplesOfTheApplicableRules_AreListedOnceEachInManifestOrder()
    {
        RuleEngine engine = EngineOf(
            Rule("Src", "Lay", "a"),
            Rule("Src", "Billing", "b"),
            Rule("\"*\"", "\"N:Acme.X\"", "a"),
            Rule("Lay", "Src", "unrelated"));

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Other"));

        Assert.Equal(UseDecisionKind.NotAllowed, decision.Kind);
        Assert.Equal(["a", "b"], decision.Principles);
    }

    [Fact]
    public void ADebtTarget_IsHitWhenItAllowsTheUse()
    {
        ArchitectureManifest manifest = ParseManifest(Lines([.. _definitions, "rules:", .. Rule("Src", "Lay", "a", debt: true)]));
        RuleEngine engine = new(manifest);

        _ = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"));

        Assert.Same(manifest.Rules[0].To[0], Assert.Single(engine.HitDebtTargets));
    }

    [Fact]
    public void ADebtTarget_IsHitEvenWhenANonDebtRuleAllowsTheUseToo()
    {
        ArchitectureManifest manifest = ParseManifest(Lines(
            [.. _definitions, "rules:", .. Rule("Src", "Lay", "a"), .. Rule("Src", "Lay", "b", debt: true)]));
        RuleEngine engine = new(manifest);

        _ = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"));

        Assert.Same(manifest.Rules[1].To[0], Assert.Single(engine.HitDebtTargets));
    }

    [Fact]
    public void ADebtTarget_IsNotHitByAUseItDoesNotAllow()
    {
        ArchitectureManifest manifest = ParseManifest(Lines(
            [.. _definitions, "rules:", .. Rule("Src", "Lay", "a"), .. Rule("Src", "Billing", "b", debt: true)]));
        RuleEngine engine = new(manifest);

        _ = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"));
        _ = engine.Decide("Acme.Src", TypeIn("Acme.Src"));

        Assert.Empty(engine.HitDebtTargets);
    }

    [Fact]
    public void ANonDebtTarget_IsNeverHit()
    {
        RuleEngine engine = EngineOf(Rule("Src", "Lay"));

        _ = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"));

        Assert.Empty(engine.HitDebtTargets);
    }

    [Fact]
    public void ATarget_IsInHitTargetsWhenItAllowsAUseAndAnotherTargetOfTheRuleIsNot()
    {
        ArchitectureManifest manifest = ParseManifest(Lines([.. _definitions, "rules:", .. Rule("Src", "Lay, Billing", "a")]));
        RuleEngine engine = new(manifest);

        _ = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"));

        Assert.Same(manifest.Rules[0].To[0], Assert.Single(engine.HitTargets));
        Assert.DoesNotContain(manifest.Rules[0].To[1], engine.HitTargets);
    }

    [Fact]
    public void ATarget_IsInHitTargetsWhetherOrNotItsRuleIsDebt()
    {
        ArchitectureManifest manifest = ParseManifest(Lines(
            [.. _definitions, "rules:", .. Rule("Src", "Lay", "a"), .. Rule("Src", "Lay", "b", debt: true)]));
        RuleEngine engine = new(manifest);

        _ = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"));

        Assert.Equal(2, engine.HitTargets.Count);
        Assert.Contains(manifest.Rules[0].To[0], engine.HitTargets);
        Assert.Contains(manifest.Rules[1].To[0], engine.HitTargets);
        Assert.Same(manifest.Rules[1].To[0], Assert.Single(engine.HitDebtTargets));
    }

    [Fact]
    public void NoTarget_IsInHitTargetsForAUseNoRuleAllowsOrASameNamespaceUseOrADeniedUse()
    {
        RuleEngine engine = EngineOf(Rule("Src", "Lay"), Rule("Src", "bad"));

        _ = engine.Decide("Acme.Src", TypeIn("Acme.Other"));
        _ = engine.Decide("Acme.Src", TypeIn("Acme.Src"));
        UseDecision denied = engine.Decide("Acme.Src", Used("Acme.Db", "T:Acme.Db.Secret"));

        Assert.Equal(UseDecisionKind.Denied, denied.Kind);
        Assert.Empty(engine.HitTargets);
    }

    [Fact]
    public void AUseAllowedOnlyByADebtRule_IsDebtOnlyWhenAskedAndPlainAllowedOtherwise()
    {
        ArchitectureManifest manifest = ParseManifest(Lines([.. _definitions, "rules:", .. Rule("Src", "Lay", "a", debt: true)]));
        RuleEngine engine = new(manifest);
        UsedSymbol used = TypeIn("Acme.Lay.Core");

        UseDecision debtOnly = engine.Decide("Acme.Src", used, reportDebtOnly: true);
        UseDecision plain = engine.Decide("Acme.Src", used, reportDebtOnly: false);

        Assert.Equal(UseDecisionKind.Allowed, debtOnly.Kind);
        Assert.True(debtOnly.IsDebtOnly);
        DebtEdge edge = Assert.Single(debtOnly.DebtEdges);
        Assert.Same(manifest.Rules[0], edge.Rule);
        Assert.Same(manifest.Rules[0].To[0], edge.Target);
        Assert.Same(UseDecision.Allowed, plain);
        Assert.False(plain.IsDebtOnly);
        Assert.Empty(plain.DebtEdges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AUseAllowedByADebtRuleAndAnOrdinaryRule_IsThePlainAllowedSingleton(bool reportDebtOnly)
    {
        RuleEngine engine = EngineOf(Rule("Src", "Lay", "a", debt: true), Rule("Src", "Lay", "b"));

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"), reportDebtOnly);

        Assert.Same(UseDecision.Allowed, decision);
        Assert.False(decision.IsDebtOnly);
    }

    [Fact]
    public void AUseAllowedByTwoDebtRules_ListsBothEdgesInManifestOrder()
    {
        ArchitectureManifest manifest = ParseManifest(Lines(
            [.. _definitions, "rules:", .. Rule("Src", "Lay", "a", debt: true), .. Rule("Src", "Billing, Lay", "b", debt: true)]));
        RuleEngine engine = new(manifest);

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"), reportDebtOnly: true);

        Assert.True(decision.IsDebtOnly);
        Assert.Equal(2, decision.DebtEdges.Length);
        Assert.Same(manifest.Rules[0], decision.DebtEdges[0].Rule);
        Assert.Same(manifest.Rules[0].To[0], decision.DebtEdges[0].Target);
        Assert.Same(manifest.Rules[1], decision.DebtEdges[1].Rule);
        Assert.Same(manifest.Rules[1].To[1], decision.DebtEdges[1].Target);
    }

    [Fact]
    public void AUseAllowedByTwoTargetsOfOneDebtRule_ListsBothEdgesInManifestOrder()
    {
        ArchitectureManifest manifest = ParseManifest(Lines(
            [.. _definitions, "rules:", .. Rule("Src", "Lay, \"N:Acme.Lay.*\"", "a", debt: true)]));
        RuleEngine engine = new(manifest);

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"), reportDebtOnly: true);

        Assert.Equal(2, decision.DebtEdges.Length);
        Assert.Same(manifest.Rules[0], decision.DebtEdges[0].Rule);
        Assert.Same(manifest.Rules[0], decision.DebtEdges[1].Rule);
        Assert.Same(manifest.Rules[0].To[0], decision.DebtEdges[0].Target);
        Assert.Same(manifest.Rules[0].To[1], decision.DebtEdges[1].Target);
    }

    [Theory]
    [InlineData("Acme.Db", "T:Acme.Db.Secret")]
    [InlineData("Acme.Db.Hidden", "T:Acme.Db.Hidden.Thing")]
    public void ADeniedUse_IsTheSameInBothModesAndCarriesNoDebtEdges(string ns, string id)
    {
        RuleEngine engine = EngineOf(Rule("Src", "bad", "layered", debt: true));

        UseDecision off = engine.Decide("Acme.Src", Used(ns, id), reportDebtOnly: false);
        UseDecision on = engine.Decide("Acme.Src", Used(ns, id), reportDebtOnly: true);

        Assert.Equal(UseDecisionKind.Denied, on.Kind);
        Assert.Equal(off.Kind, on.Kind);
        Assert.Equal(off.DenyId, on.DenyId, StringComparer.Ordinal);
        Assert.Equal(off.Principle, on.Principle, StringComparer.Ordinal);
        Assert.Equal(off.Source, on.Source, StringComparer.Ordinal);
        Assert.Empty(on.DebtEdges);
        Assert.False(on.IsDebtOnly);
    }

    [Fact]
    public void ANotAllowedUse_IsTheSameInBothModesAndCarriesNoDebtEdges()
    {
        RuleEngine engine = EngineOf(Rule("Src", "Lay", "a", debt: true), Rule("Src", "Billing", "b"));

        UseDecision off = engine.Decide("Acme.Src", TypeIn("Acme.Other"), reportDebtOnly: false);
        UseDecision on = engine.Decide("Acme.Src", TypeIn("Acme.Other"), reportDebtOnly: true);

        Assert.Equal(UseDecisionKind.NotAllowed, on.Kind);
        Assert.Equal(off.Kind, on.Kind);
        Assert.Equal(["a", "b"], on.Principles);
        Assert.Equal(off.Principles, on.Principles);
        Assert.Empty(on.DebtEdges);
        Assert.False(on.IsDebtOnly);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASameNamespaceUse_IsTheAllowedSingletonInBothModes(bool reportDebtOnly)
    {
        RuleEngine engine = EngineOf(Rule("Src", "Lay", "a", debt: true));

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Src"), reportDebtOnly);

        Assert.Same(UseDecision.Allowed, decision);
    }

    [Fact]
    public void HitRecording_IsIdenticalWhetherOrNotDebtOnlyIsReported()
    {
        ArchitectureManifest manifest = ParseManifest(Lines(
            [.. _definitions, "rules:", .. Rule("Src", "Lay", "a", debt: true), .. Rule("Src", "Billing", "b"), .. Rule("Src", "bad", "c", debt: true)]));
        RuleEngine on = new(manifest);
        RuleEngine off = new(manifest);
        UsedSymbol[] uses =
        [
            TypeIn("Acme.Lay.Core"),
            TypeIn("Acme.Billing.Core"),
            TypeIn("Acme.Other"),
            TypeIn("Acme.Src"),
            Used("Acme.Db", "T:Acme.Db.Secret"),
            Used("Acme.Db", "T:Acme.Db.Plain"),
        ];

        foreach (UsedSymbol use in uses)
        {
            _ = on.Decide("Acme.Src", use, reportDebtOnly: true);
            _ = off.Decide("Acme.Src", use, reportDebtOnly: false);
        }

        Assert.NotEmpty(off.HitRules);
        Assert.NotEmpty(off.HitDebtTargets);
        Assert.Equal(off.HitRules.Count, on.HitRules.Count);
        Assert.True(off.HitRules.All(r => on.HitRules.Contains(r)));
        Assert.Equal(off.HitTargets.Count, on.HitTargets.Count);
        Assert.True(off.HitTargets.All(t => on.HitTargets.Contains(t)));
        Assert.Equal(off.HitDebtTargets.Count, on.HitDebtTargets.Count);
        Assert.True(off.HitDebtTargets.All(t => on.HitDebtTargets.Contains(t)));
    }

    [Fact]
    public void ADebtEdge_RejectsANullRuleOrTarget()
    {
        ArchitectureManifest manifest = ParseManifest(Lines([.. _definitions, "rules:", .. Rule("Src", "Lay", "a", debt: true)]));

        _ = Assert.Throws<ArgumentNullException>(() => new DebtEdge(null!, manifest.Rules[0].To[0]));
        _ = Assert.Throws<ArgumentNullException>(() => new DebtEdge(manifest.Rules[0], null!));
    }

    [Fact]
    public void ADebtOnlyDecision_PrintsAsAllowedDebtOnly()
    {
        RuleEngine engine = EngineOf(Rule("Src", "Lay", "a", debt: true));

        UseDecision decision = engine.Decide("Acme.Src", TypeIn("Acme.Lay.Core"), reportDebtOnly: true);

        Assert.Equal("allowed (debt only)", decision.ToString(), StringComparer.Ordinal);
        Assert.Equal("allowed", UseDecision.Allowed.ToString(), StringComparer.Ordinal);
    }

    private static UsedSymbol UsedFromInvocation(string invocationText)
    {
        const string Source = """
            namespace Db
            {
                public static class Gate
                {
                    public static int Twice(this string s) => 1;
                    public static T Id<T>(T value) => value;
                }
            }

            namespace Acme.Src
            {
                using Db;

                public class C
                {
                    public void M() { _ = INVOCATION; }
                }
            }
            """;

        CancellationToken token = TestContext.Current.CancellationToken;
        CSharpCompilation compilation = DependencyHarness.Compile([("/src/c.cs", Source.Replace("INVOCATION", invocationText, StringComparison.Ordinal))], extraReferences: null, token);
        SyntaxTree tree = compilation.SyntaxTrees.Single();

        InvocationExpressionSyntax invocation = tree.GetRoot(token).DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        return UsedSymbol.From(compilation.GetSemanticModel(tree).GetSymbolInfo(invocation, token).Symbol!);
    }
}
