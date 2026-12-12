using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// SYA0001 to SYA0004 through the analyzer (0003 R-002 to R-005, R-020, R-021, R-031, R-040).
/// </summary>
public sealed class DependencyAnalyzerTests
{
    private static readonly string _layered = Lines(
        "version: 1",
        "layers:",
        "  Domain:",
        "    namespaces: [\"App.Domain\"]",
        "  Application:",
        "    namespaces: [\"App.Application\"]",
        "  Infrastructure:",
        "    namespaces: [\"App.Infrastructure\"]",
        "rules:",
        "  - from: Domain",
        "    to: [\"@dotnet-core\", Domain]",
        "    principle: pure-domain",
        "  - from: Application",
        "    to: [\"@dotnet-core\", Domain]",
        "    principle: layered-dependencies",
        "  - from: Infrastructure",
        "    to: [\"@dotnet-core\", Domain, Application]",
        "    principle: infra");

    private static string[] Ids(ImmutableArray<Diagnostic> found) => [.. found.Select(d => d.Id).Order(StringComparer.Ordinal)];

    // ---- SYA0001 ----

    [Fact]
    public async Task AUseNoRuleAllows_IsSya0001WithThePrinciplesOfTheRulesForTheSourceAsync()
    {
        const string Source = "namespace App.Application { public class Handler { public App.Infrastructure.Widget W; } }";

        Diagnostic only = await DependencyHarness.AssertRefusedUseAsync(
            _layered,
            Source,
            "/src/handler.cs",
            "'App.Application' uses 'App.Infrastructure.Widget' (App.Infrastructure), which no rule in architecture.yaml allows (rules for 'App.Application': layered-dependencies)");
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Equal("Architecture", only.Descriptor.Category, StringComparer.Ordinal);
        Assert.Equal("/src/handler.cs", only.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Equal("Widget", DependencyHarness.TextOf(only.Location), StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheDistinctPrinciplesOfEveryApplicableRule_AreListedAsync()
    {
        string yaml = Lines(
            "version: 1",
            "layers:",
            "  Application:",
            "    namespaces: [\"App.Application\"]",
            "rules:",
            "  - from: Application",
            "    to: [\"@dotnet-core\"]",
            "    principle: layered-dependencies",
            "  - from: \"*\"",
            "    to: [\"N:App.Domain\"]",
            "    principle: base-allowed",
            "  - from: Application",
            "    to: [\"N:App.Domain\"]",
            "    principle: layered-dependencies");
        const string Source = "namespace App.Application { public class Handler { public App.Infrastructure.Widget W; } }";

        _ = await DependencyHarness.AssertRefusedUseAsync(
            yaml,
            Source,
            "/src/handler.cs",
            "'App.Application' uses 'App.Infrastructure.Widget' (App.Infrastructure), which no rule in architecture.yaml allows (rules for 'App.Application': layered-dependencies, base-allowed)");
    }

    [Fact]
    public async Task ASourceNamespaceWithNoRule_SaysSoAsync()
    {
        const string Source = "namespace Other.Ns { public class Handler { public App.Infrastructure.Widget W; } }";

        _ = await DependencyHarness.AssertRefusedUseAsync(
            _layered,
            Source,
            "/src/handler.cs",
            "'Other.Ns' uses 'App.Infrastructure.Widget' (App.Infrastructure), which no rule in architecture.yaml allows (no rule applies to 'Other.Ns')");
    }

    [Fact]
    public async Task AUseARuleAllows_ReportsNothingAsync()
    {
        const string Source = "namespace App.Infrastructure { public class Handler { public App.Infrastructure.Widget W; public System.Text.StringBuilder B; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            _layered,
            ("/src/widget.cs", DependencyHarness.Widget),
            ("/src/handler.cs", Source));

        Assert.Empty(found);
    }

    [Fact]
    public async Task ALayerRestrictedToDotnetCore_MayUseSystemCollectionsFrozenAsync()
    {
        const string Source = """
            namespace App.Domain
            {
                public class Lookup
                {
                    private readonly System.Collections.Frozen.FrozenDictionary<string, int> _map =
                        System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(new System.Collections.Generic.Dictionary<string, int>());

                    private readonly System.Collections.Frozen.FrozenSet<string> _set =
                        System.Collections.Frozen.FrozenSet.ToFrozenSet(new System.Collections.Generic.HashSet<string>());

                    public int Count => _map.Count + _set.Count;
                }
            }
            """;
        MetadataReference collections = MetadataReference.CreateFromFile(typeof(ImmutableArray).Assembly.Location);

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            _layered,
            [("/src/lookup.cs", Source)],
            DependencyHarness.Token,
            extraReferences: [collections]);

        Assert.Empty(found);
    }

    [Fact]
    public async Task TheGlobalNamespace_IsASourceNamespaceNamedByTheEmptyStringAsync()
    {
        const string Source = "public class Handler { public App.Infrastructure.Widget W; }";

        _ = await DependencyHarness.AssertRefusedUseAsync(
            _layered,
            Source,
            "/src/handler.cs",
            "'' uses 'App.Infrastructure.Widget' (App.Infrastructure), which no rule in architecture.yaml allows (no rule applies to '')");
    }

    // S-2

    [Fact]
    public async Task ApplicationUsingAnInfrastructureType_FailsTheBuildAsync()
    {
        const string Source = """
            using App.Infrastructure;

            namespace App.Application
            {
                public class Handler
                {
                    public void Handle()
                    {
                        Widget widget = new Widget();
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            _layered,
            ("/src/widget.cs", DependencyHarness.Widget),
            ("/src/handler.cs", Source));

        Assert.Equal(["SYA0001", "SYA0001"], Ids(found));
        Assert.All(found, d => Assert.Contains("'App.Application' uses 'App.Infrastructure.Widget'", MessageOf(d), StringComparison.Ordinal));
    }

    // ---- SYA0002 ----

    // S-1
    [Fact]
    public async Task DomainCallingDateTimeUtcNow_IsSya0002Async()
    {
        const string Source = """
            namespace App.Domain
            {
                public class Clock
                {
                    public object Now = System.DateTime.UtcNow;
                }
            }
            """;

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(_layered, ("/src/clock.cs", Source));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0002", only.Id, StringComparer.Ordinal);
        Assert.Equal("[pure-domain] 'System.DateTime.UtcNow' is denied for 'App.Domain' by @dotnet-core" + FixClauses.Sya0002, MessageOf(only), StringComparer.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Equal("UtcNow", DependencyHarness.TextOf(only.Location), StringComparer.Ordinal);
    }

    [Fact]
    public async Task DomainUsingTheClockThroughAnAllowedMember_ReportsNothingAsync()
    {
        const string Source = """
            namespace App.Domain
            {
                public class Clock
                {
                    public long Ticks = System.TimeSpan.Zero.Ticks;
                    public System.DateTime Epoch = System.DateTime.MinValue;
                }
            }
            """;

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(_layered, ("/src/clock.cs", Source));

        Assert.Empty(found);
    }

    [Fact]
    public async Task ADeniedTypeOfALayer_IsSya0002ByTheLayerAsync()
    {
        string yaml = Lines(
            "version: 1",
            "layers:",
            "  Domain:",
            "    namespaces: [\"App.Domain\"]",
            "    deny: [\"T:App.Infrastructure.Widget\"]",
            "rules:",
            "  - from: Domain",
            "    to: [\"@dotnet-core\", \"N:App.Infrastructure\"]",
            "    principle: pure-domain");
        const string Source = "namespace App.Domain { public class C { public App.Infrastructure.Widget W; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, ("/src/widget.cs", DependencyHarness.Widget), ("/src/c.cs", Source));

        Assert.Equal(
            "[layer-deny] 'App.Infrastructure.Widget' is denied for 'App.Domain' by layer 'Domain'" + FixClauses.Sya0002,
            MessageOf(Assert.Single(found)),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task ADeniedTypeOfASet_IsSya0002BySetAsync()
    {
        string yaml = Lines(
            "version: 1",
            "layers:",
            "  Domain:",
            "    namespaces: [\"App.Domain\"]",
            "sets:",
            "  infra:",
            "    allow: [\"N:App.Infrastructure\"]",
            "    deny: [\"T:App.Infrastructure.Widget\"]",
            "rules:",
            "  - from: Domain",
            "    to: [infra]",
            "    principle: layered-dependencies");
        const string Source = "namespace App.Domain { public class C { public App.Infrastructure.Widget W; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, ("/src/widget.cs", DependencyHarness.Widget), ("/src/c.cs", Source));

        Assert.Equal(
            "[layered-dependencies] 'App.Infrastructure.Widget' is denied for 'App.Domain' by set 'infra'" + FixClauses.Sya0002,
            MessageOf(Assert.Single(found)),
            StringComparer.Ordinal);
    }

    // ---- SYA0003 ----

    [Fact]
    public async Task AThreeNamespaceCycle_IsOneSya0003AtTheFirstUseOfTheEdgeLeavingTheSmallestNamespaceAsync()
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            Everything("A.*"),
            ("/src/three.cs", CycleFile("A.Three", "A.One.OneType", "ThreeType")),
            ("/src/two.cs", CycleFile("A.Two", "A.Three.ThreeType", "TwoType")),
            ("/src/one.cs", CycleFile("A.One", "A.Two.TwoType", "OneType")));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0003", only.Id, StringComparer.Ordinal);
        Assert.Equal("namespace cycle: A.One → A.Two → A.Three → A.One" + FixClauses.Sya0003, MessageOf(only), StringComparer.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Contains(WellKnownDiagnosticTags.CompilationEnd, only.Descriptor.CustomTags, StringComparer.Ordinal);
        FileLinePositionSpan span = only.Location.GetLineSpan();
        Assert.Equal("/src/one.cs", span.Path, StringComparer.Ordinal);
        Assert.Equal(4, span.StartLinePosition.Line);
        Assert.Equal("TwoType", DependencyHarness.TextOf(only.Location), StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheCycleIsLocatedAtTheFirstUseByFilePathThenPositionAsync()
    {
        const string Early = "namespace A.One { public class Early { public A.Two.TwoType G; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            Everything("A.*"),
            ("/src/one.cs", CycleFile("A.One", "A.Two.TwoType", "OneType")),
            ("/src/aa.cs", Early),
            ("/src/two.cs", CycleFile("A.Two", "A.One.OneType", "TwoType")));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("namespace cycle: A.One → A.Two → A.One" + FixClauses.Sya0003, MessageOf(only), StringComparer.Ordinal);
        Assert.Equal("/src/aa.cs", only.Location.GetLineSpan().Path, StringComparer.Ordinal);
    }

    [Fact]
    public async Task ACycleIsReportedEvenWhenEveryEdgeIsAllowedAndOnceForTheWholeComponentAsync()
    {
        const string One = "namespace A.One { public class OneType { public A.Two.TwoType F; } }";
        const string Two = "namespace A.Two { public class TwoType { public A.One.OneType F; public A.Three.ThreeType G; } }";
        const string Three = "namespace A.Three { public class ThreeType { public A.Two.TwoType F; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(Everything("A.*"), ("/src/one.cs", One), ("/src/two.cs", Two), ("/src/three.cs", Three));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0003", only.Id, StringComparer.Ordinal);
        Assert.Equal("namespace cycle: A.One → A.Two → A.One" + FixClauses.Sya0003, MessageOf(only), StringComparer.Ordinal);
    }

    [Fact]
    public async Task TwoSeparateCycles_AreTwoDiagnosticsAsync()
    {
        const string AOne = "namespace A.One { public class T { public A.Two.T F; } }";
        const string ATwo = "namespace A.Two { public class T { public A.One.T F; } }";
        const string BOne = "namespace B.One { public class T { public B.Two.T F; } }";
        const string BTwo = "namespace B.Two { public class T { public B.One.T F; } }";
        string yaml = Lines(
            "version: 1",
            "rules:",
            "  - from: \"*\"",
            "    to: [\"N:A.*\", \"N:B.*\"]",
            "    principle: anything");

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, ("/src/a1.cs", AOne), ("/src/a2.cs", ATwo), ("/src/b1.cs", BOne), ("/src/b2.cs", BTwo));

        Assert.Equal(["SYA0003", "SYA0003"], Ids(found));
        Assert.Equal(
            ["namespace cycle: A.One → A.Two → A.One" + FixClauses.Sya0003, "namespace cycle: B.One → B.Two → B.One" + FixClauses.Sya0003],
            [.. found.Select(d => MessageOf(d)).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public async Task ACycleBehindADeadEnd_IsFoundByBacktrackingAsync()
    {
        // A → B, B → C, B → D, C → B, D → A: the depth-first walk from A tries B → C first, which only leads back to B.
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            Everything("App.*"),
            ("/src/a.cs", CycleFile("App.A", "App.B.BType", "AType")),
            ("/src/b.cs", "namespace App.B { public class BType { public App.C.CType C; public App.D.DType D; } }"),
            ("/src/c.cs", CycleFile("App.C", "App.B.BType", "CType")),
            ("/src/d.cs", CycleFile("App.D", "App.A.AType", "DType")));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0003", only.Id, StringComparer.Ordinal);
        Assert.Equal("namespace cycle: App.A → App.B → App.D → App.A" + FixClauses.Sya0003, MessageOf(only), StringComparer.Ordinal);
        Assert.Equal("/src/a.cs", only.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Equal(4, only.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Equal("BType", DependencyHarness.TextOf(only.Location), StringComparer.Ordinal);
    }

    [Fact]
    public async Task EveryCycleDiagnostic_HasASourceLocationAsync()
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            Everything("A.*", "B.*"),
            ("/src/a1.cs", CycleFile("A.One", "A.Two.TwoType", "OneType")),
            ("/src/a2.cs", CycleFile("A.Two", "A.One.OneType", "TwoType")),
            ("/src/b1.cs", CycleFile("B.One", "B.Two.TwoType", "OneType")),
            ("/src/b2.cs", CycleFile("B.Two", "B.One.OneType", "TwoType")));

        Assert.Equal(["SYA0003", "SYA0003"], Ids(found));
        Assert.All(found, d => Assert.NotEqual(Location.None, d.Location));
        Assert.All(found, d => Assert.True(d.Location.IsInSource));
        Assert.Equal(
            ["/src/a1.cs", "/src/b1.cs"],
            [.. found.Select(d => d.Location.GetLineSpan().Path).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public async Task AChainOfNamespaces_IsNotACycleAsync()
    {
        const string One = "namespace A.One { public class OneType { public A.Two.TwoType F; public System.Text.StringBuilder B; } }";
        const string Two = "namespace A.Two { public class TwoType { public A.Three.ThreeType F; public System.Text.StringBuilder B; } }";
        const string Three = "namespace A.Three { public class ThreeType { public System.Text.StringBuilder B; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(Everything("A.*", "System.Text"), ("/src/one.cs", One), ("/src/two.cs", Two), ("/src/three.cs", Three));

        Assert.Empty(found);
    }

    [Fact]
    public async Task ANamespaceOutsideTheCompilation_NeverClosesACycleAsync()
    {
        CSharpCompilation library = CreateHookLibrary();
        const string One = "namespace A.One { public class OneType { public Lib.Hook H; public A.Two.TwoType F; } }";
        const string Two = "namespace A.Two { public class TwoType { public Lib.Hook H; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            Everything("A.*", "Lib"),
            [("/src/one.cs", One), ("/src/two.cs", Two)],
            DependencyHarness.Token,
            extraReferences: [library.ToMetadataReference()]);

        Assert.Empty(found);
    }

    private static CSharpCompilation CreateHookLibrary()
    {
        return CSharpCompilation.Create(
            "Lib",
            [CSharpSyntaxTree.ParseText("namespace Lib { public class Hook { } }", cancellationToken: DependencyHarness.Token)],
            [ManifestHarness.CoreLibraryReference],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    // ---- SYA0004 ----

    private static readonly string[] _debtManifest =
    [
        "version: 1",
        "layers:",
        "  Domain:",
        "    namespaces: [\"App.Domain\"]",
        "  Application:",
        "    namespaces: [\"App.Application\"]",
        "rules:",
        "  - from: Domain",
        "    to: [\"@dotnet-core\", Domain]",
        "    principle: pure-domain",
        "  - from: Domain",
        "    to: [\"N:System.IO\"]",
        "    principle: pure-domain",
        "    debt: true",
        "    reason: \"legacy file access\"",
        "  - from: Application",
        "    to: [\"N:System.IO\"]",
        "    principle: layered-dependencies",
        "    debt: true",
        "    reason: \"migration pending\"",
    ];

    // S-3
    [Fact]
    public async Task ADebtEdgeWithNoUse_IsSya0004AtTheTargetInTheManifestAsync()
    {
        const string Source = "namespace App.Domain { public class C { public int F; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(Lines(_debtManifest), ("/src/c.cs", Source));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0004", only.Id, StringComparer.Ordinal);
        Assert.Equal(
            "the debt edge 'Domain' → 'N:System.IO' no longer occurs in this project" + FixClauses.Sya0004,
            MessageOf(only),
            StringComparer.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, only.Severity);
        Assert.Contains(WellKnownDiagnosticTags.CompilationEnd, only.Descriptor.CustomTags, StringComparer.Ordinal);
        Assert.Equal(RepoManifestPath, only.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Equal(Array.FindIndex(_debtManifest, l => l.Contains("N:System.IO", StringComparison.Ordinal)), LineOf(only));
    }

    [Theory]
    [InlineData("N:System.IO")]
    [InlineData("@dotnet-core")]
    [InlineData("Application")]
    [InlineData("infra")]
    public async Task AStaleDebtTarget_IsNamedAsWrittenInTheMessageAsync(string target)
    {
        string[] manifest =
        [
            "version: 1",
            "layers:",
            "  Domain:",
            "    namespaces: [\"App.Domain\"]",
            "  Application:",
            "    namespaces: [\"App.Application\"]",
            "sets:",
            "  infra:",
            "    allow: [\"N:App.Infrastructure\"]",
            "rules:",
            "  - from: Domain",
            "    to: [\"" + target + "\"]",
            "    principle: pure-domain",
            "    debt: true",
            "    reason: \"legacy\"",
        ];

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(Lines(manifest), ("/src/c.cs", "namespace App.Domain { public class C { } }"));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0004", only.Id, StringComparer.Ordinal);
        Assert.Equal(
            "the debt edge 'Domain' → '" + target + "' no longer occurs in this project" + FixClauses.Sya0004,
            MessageOf(only),
            StringComparer.Ordinal);
        Assert.Equal(RepoManifestPath, only.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Equal(Array.FindIndex(manifest, l => l.Contains("to: [", StringComparison.Ordinal)), LineOf(only));
    }

    [Fact]
    public async Task ADebtEdgeThatIsStillUsed_IsSilentAsync()
    {
        const string Source = "namespace App.Domain { public class C { public string F = System.IO.Path.GetFullPath(\"\"); } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(Lines(_debtManifest), ("/src/c.cs", Source));

        Assert.Empty(found);
    }

    [Fact]
    public async Task ADebtRuleWhoseFromMatchesNoNamespaceOfTheCompilation_IsSilentAsync()
    {
        const string Source = "namespace App.Domain { public class C { public string F = System.IO.Path.GetFullPath(\"\"); } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(Lines(_debtManifest), ("/src/c.cs", Source));

        Assert.Empty(found);
    }

    // ---- when the rules run ----

    [Theory]
    [InlineData("build_property.IsTestProject", "true")]
    [InlineData("build_property.IsTestProject", "TRUE")]
    [InlineData("build_property.IsTestingPlatformApplication", "true")]
    public async Task ATestProject_GetsNoDependencyRulesAsync(string key, string value)
    {
        const string Source = "namespace App.Domain { public class C { public object Now = System.DateTime.UtcNow; public App.Infrastructure.Widget W; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            _layered,
            [("/src/widget.cs", DependencyHarness.Widget), ("/src/c.cs", Source)],
            DependencyHarness.Token,
            DependencyHarness.Properties(key, value));

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("build_property.IsTestProject", "false")]
    [InlineData("build_property.IsTestingPlatformApplication", "false")]
    public async Task AProjectThatIsNotATestProject_GetsTheRulesAsync(string key, string value)
    {
        const string Source = "namespace App.Domain { public class C { public object Now = System.DateTime.UtcNow; public App.Infrastructure.Widget W; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(
            _layered,
            [("/src/widget.cs", DependencyHarness.Widget), ("/src/c.cs", Source)],
            DependencyHarness.Token,
            DependencyHarness.Properties(key, value));

        Assert.Equal(["SYA0001", "SYA0002"], Ids(found));
    }

    [Fact]
    public async Task AnInvalidManifest_ReportsOnlySya0901Async()
    {
        string yaml = Lines(
            "version: 1",
            "rules:",
            "  - from: Nowhere",
            "    to: [Nowhere]",
            "    principle: p");
        const string Source = "namespace App.Domain { public class C { public object Now = System.DateTime.UtcNow; public App.Infrastructure.Widget W; } }";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunAsync(yaml, ("/src/widget.cs", DependencyHarness.Widget), ("/src/c.cs", Source));

        Assert.NotEmpty(found);
        Assert.All(found, d => Assert.Equal("SYA0901", d.Id, StringComparer.Ordinal));
    }

    [Fact]
    public async Task GeneratedCode_IsNotAnalysedAsync()
    {
        const string Body = "namespace App.Domain { public class C { public object Now = System.DateTime.UtcNow; public App.Infrastructure.Widget W; } }";

        ImmutableArray<Diagnostic> generated = await DependencyHarness.RunAsync(_layered, ("/src/widget.cs", DependencyHarness.Widget), ("/src/c.g.cs", "// <auto-generated/>\n" + Body));
        ImmutableArray<Diagnostic> handWritten = await DependencyHarness.RunAsync(_layered, ("/src/widget.cs", DependencyHarness.Widget), ("/src/c.cs", Body));

        Assert.Empty(generated);
        Assert.Equal(["SYA0001", "SYA0002"], Ids(handWritten));
    }

    // ---- helpers ----

    private static string Everything(params string[] namespaces)
    {
        return Lines(
            "version: 1",
            "rules:",
            "  - from: \"*\"",
            "    to: [" + string.Join(", ", namespaces.Select(n => "\"N:" + n + "\"")) + "]",
            "    principle: anything");
    }

    // The use sits on line 4 (zero-based), so a location assertion can tell it from the declarations around it.
    private static string CycleFile(string ns, string usedType, string className)
        => $"namespace {ns}\n{{\n    public class {className}\n    {{\n        public {usedType} F;\n    }}\n}}\n";
}
