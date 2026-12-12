using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// SYA0003 and the profile-mode signal <c>build_property.Sy11aProfileMode</c> (0006 R-050a, R-052 last paragraph): in profile
/// mode a cycle whose every edge a <c>debt</c> rule covers is the recorded state; in every other mode it is still an error.
/// </summary>
public sealed class DependencyAnalyzerProfileCycleTests
{
    private const string ProfileKey = "build_property.Sy11aProfileMode";

    private const string One = "namespace A.One { public class OneType { public A.Two.TwoType F; } }";

    private const string Two = "namespace A.Two { public class TwoType { public A.One.OneType F; } }";

    private const string Cycle = "namespace cycle: A.One → A.Two → A.One" + FixClauses.Sya0003;

    private static readonly string _layers = Header + Layer("One", "A.One") + Layer("Two", "A.Two") + Layer("Three", "A.Three");

    private static readonly string _bothEdgesDebt = _layers + "rules:\n" + DebtRule("One", "Two") + DebtRule("Two", "One");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Header => Lines("version: 1", "layers:");

    private static string Layer(string name, string pattern) => Lines($"  {name}:", $"    namespaces: [\"{pattern}\"]");

    private static string PlainRule(string from, string to) => Lines($"  - from: {from}", $"    to: [{to}]", "    principle: p");

    private static string DebtRule(string from, string to)
        => PlainRule(from, to) + Lines("    debt: true", "    reason: \"namespace cycle (init)\"");

    // The one SYA0003 of the run, with the cycle message.
    private static Diagnostic SingleCycle(ImmutableArray<Diagnostic> found, string message = Cycle)
    {
        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0003", only.Id, StringComparer.Ordinal);
        Assert.Equal(message, MessageOf(only), StringComparer.Ordinal);
        return only;
    }

    // The analyzer options of a run with the profile-mode signal set to profileMode, or without it for null.
    private static Dictionary<string, string>? Profile(string? profileMode)
        => profileMode is null ? null : DependencyHarness.Properties(ProfileKey, profileMode);

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("")]
    [InlineData("yes")]
    [InlineData("1")]
    public async Task ADebtCoveredCycle_IsStillSya0003WhenTheSignalIsMissingOrNotTrueAsync(string? profileMode)
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(_bothEdgesDebt, [("/src/one.cs", One), ("/src/two.cs", Two)], Token, Profile(profileMode));

        Assert.Equal(DiagnosticSeverity.Error, SingleCycle(found).Severity);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData("True")]
    public async Task ADebtCoveredCycle_IsNotReportedInProfileModeAsync(string profileMode)
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(_bothEdgesDebt, [("/src/one.cs", One), ("/src/two.cs", Two)], Token, Profile(profileMode));

        Assert.Empty(found);
    }

    [Fact]
    public async Task ACycleWithOneEdgeNoDebtRuleCovers_IsSya0003InProfileModeAsync()
    {
        string yaml = _layers + "rules:\n" + DebtRule("One", "Two") + PlainRule("Two", "One");

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, [("/src/one.cs", One), ("/src/two.cs", Two)], Token, Profile("true"));

        _ = SingleCycle(found);
    }

    // An edge counts as covered only when every use of it is debt-only: one use a deny or a non-debt rule also decides, or
    // that no debt rule covers, keeps the cycle an error.
    [Theory]
    [InlineData("deny-on-the-only-use")]
    [InlineData("non-debt-rule-also-allows")]
    [InlineData("second-use-denied")]
    [InlineData("second-use-of-another-symbol")]
    public async Task ADebtCoveredCycleWithAnEdgeUseThatIsNotDebtOnly_IsSya0003InProfileModeAsync(string scenario)
    {
        const string OneWithTwoUses = "namespace A.One { public class OneType { public A.Two.TwoType F; public A.Two.OtherType G; } }";
        const string TwoWithOther = "namespace A.Two { public class TwoType { public A.One.OneType F; } public class OtherType { } }";
        const string OneNamespace = "    namespaces: [\"A.One\"]\n";
        (string yaml, string one, string two) = scenario switch
        {
            "deny-on-the-only-use" => (_bothEdgesDebt.Replace(OneNamespace, OneNamespace + "    deny: [\"T:A.Two.TwoType\"]\n", StringComparison.Ordinal), One, Two),
            "non-debt-rule-also-allows" => (_bothEdgesDebt + PlainRule("One", "Two"), One, Two),
            "second-use-denied" => (_bothEdgesDebt.Replace(OneNamespace, OneNamespace + "    deny: [\"T:A.Two.OtherType\"]\n", StringComparison.Ordinal), OneWithTwoUses, TwoWithOther),
            _ => (
                _bothEdgesDebt
                    .Replace("rules:\n", "sets:\n  onlyTwoType:\n    allow: [\"T:A.Two.TwoType\"]\nrules:\n", StringComparison.Ordinal)
                    .Replace("    to: [Two]\n", "    to: [onlyTwoType]\n", StringComparison.Ordinal),
                OneWithTwoUses,
                TwoWithOther),
        };

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, [("/src/one.cs", one), ("/src/two.cs", two)], Token, Profile("true"));

        Diagnostic cycle = Assert.Single(found, d => string.Equals(d.Id, "SYA0003", StringComparison.Ordinal));
        Assert.Equal(Cycle, MessageOf(cycle), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ARecordedCycleJoinedByANewNamespace_IsSya0003InProfileModeAsync()
    {
        const string OneUsesThree = "namespace A.One { public class OneType { public A.Two.TwoType F; public A.Three.ThreeType G; } }";
        const string Three = "namespace A.Three { public class ThreeType { public A.One.OneType F; } }";
        string yaml = _bothEdgesDebt + PlainRule("One", "Three") + PlainRule("Three", "One");

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, [("/src/one.cs", OneUsesThree), ("/src/two.cs", Two), ("/src/three.cs", Three)], Token, Profile("true"));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0003", only.Id, StringComparer.Ordinal);
        Assert.StartsWith("namespace cycle: ", MessageOf(only), StringComparison.Ordinal);
        Assert.Equal("/src/one.cs", only.Location.GetLineSpan().Path, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ADebtCoveredCycleNextToAnUncoveredOne_ReportsOnlyTheUncoveredOneInProfileModeAsync()
    {
        const string BOne = "namespace B.One { public class T { public B.Two.T F; } }";
        const string BTwo = "namespace B.Two { public class T { public B.One.T F; } }";
        string yaml = Header + Layer("AOne", "A.One") + Layer("ATwo", "A.Two") + Layer("BOne", "B.One") + Layer("BTwo", "B.Two")
            + "rules:\n" + DebtRule("AOne", "ATwo") + DebtRule("ATwo", "AOne") + PlainRule("BOne", "BTwo") + PlainRule("BTwo", "BOne");

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, [("/src/a1.cs", One), ("/src/a2.cs", Two), ("/src/b1.cs", BOne), ("/src/b2.cs", BTwo)], Token, Profile("true"));

        _ = SingleCycle(found, "namespace cycle: B.One → B.Two → B.One" + FixClauses.Sya0003);
    }
}
