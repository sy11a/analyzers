using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using static Sy11a.Architecture.Tests.ManifestHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The reserved <c>&lt;global&gt;</c> pattern through the analyzer (0003 R-003a): top-level statements, types declared outside
/// any namespace and assembly attributes are checked with the empty source or target namespace, and nothing exempts them.
/// </summary>
public sealed class DependencyGlobalNamespaceTests
{
    private const string Marker = """
        namespace App.Infrastructure
        {
            public sealed class MarkerAttribute : System.Attribute { }
        }
        """;

    private const string TopLevel = "var widget = new App.Infrastructure.Widget();";

    private static readonly string _noGlobalLayer = Lines(
        "version: 1",
        "layers:",
        "  Infra:",
        "    namespaces: [\"App.Infrastructure\"]",
        "rules:",
        "  - from: Infra",
        "    to: [\"@dotnet-core\"]",
        "    principle: infra");

    private static readonly string _hostLayer = Lines(
        "version: 1",
        "layers:",
        "  host:",
        "    namespaces: [\"<global>\"]",
        "  Infra:",
        "    namespaces: [\"App.Infrastructure\"]",
        "rules:",
        "  - from: Infra",
        "    to: [\"@dotnet-core\"]",
        "    principle: infra",
        "  - from: host",
        "    to: [Infra]",
        "    principle: host-composes");

    [Fact]
    public async Task TopLevelStatements_WithNoLayerListingGlobal_AreSya0001ForTheEmptyNamespaceAsync()
    {
        Diagnostic only = await DependencyHarness.AssertRefusedUseAsync(
            _noGlobalLayer,
            TopLevel,
            "/src/program.cs",
            "'' uses 'App.Infrastructure.Widget' (App.Infrastructure), which no rule in architecture.yaml allows (no rule applies to '')",
            console: true);
        Assert.Equal("/src/program.cs", only.Location.GetLineSpan().Path, StringComparer.Ordinal);
    }

    [Fact]
    public async Task TopLevelStatements_InALayerListingGlobal_AreCheckedByItsRulesAsync()
    {
        ImmutableArray<Diagnostic> found = await DependencyHarness.RunConsoleAsync(
            _hostLayer,
            ("/src/widget.cs", DependencyHarness.Widget),
            ("/src/program.cs", TopLevel));

        Assert.Empty(found);
    }

    [Fact]
    public async Task ALayerListingGlobalWithoutARuleForTheUse_IsStillSya0001Async()
    {
        string yaml = Lines(
            "version: 1",
            "layers:",
            "  host:",
            "    namespaces: [\"<global>\"]",
            "  Infra:",
            "    namespaces: [\"App.Infrastructure\"]",
            "rules:",
            "  - from: Infra",
            "    to: [\"@dotnet-core\"]",
            "    principle: infra",
            "  - from: host",
            "    to: [\"@dotnet-core\"]",
            "    principle: host-composes");

        _ = await DependencyHarness.AssertRefusedUseAsync(
            yaml,
            TopLevel,
            "/src/program.cs",
            "'' uses 'App.Infrastructure.Widget' (App.Infrastructure), which no rule in architecture.yaml allows (rules for '': host-composes)",
            console: true);
    }

    [Fact]
    public async Task TopLevelCodeCallingDateTimeUtcNow_IsSya0002WithDotnetCoreAsync()
    {
        string yaml = Lines(
            "version: 1",
            "layers:",
            "  host:",
            "    namespaces: [\"<global>\"]",
            "rules:",
            "  - from: host",
            "    to: [\"@dotnet-core\"]",
            "    principle: pure-host");
        const string Source = "var now = System.DateTime.UtcNow;";

        ImmutableArray<Diagnostic> found = await DependencyHarness.RunConsoleAsync(yaml, ("/src/program.cs", Source));

        Diagnostic only = Assert.Single(found);
        Assert.Equal("SYA0002", only.Id, StringComparer.Ordinal);
        Assert.Equal("[pure-host] 'System.DateTime.UtcNow' is denied for '' by @dotnet-core" + FixClauses.Sya0002, MessageOf(only), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ATypeInTheGlobalNamespace_IsAllowedOnlyByARuleWhoseTargetListsGlobalAsync()
    {
        const string Legacy = "public class Legacy { }";
        const string Domain = "namespace App.Domain { public class Entity { public Legacy L; } }";

        string withoutGlobal = Lines(
            "version: 1",
            "layers:",
            "  Domain:",
            "    namespaces: [\"App.Domain\"]",
            "  Other:",
            "    namespaces: [\"App.Other\"]",
            "rules:",
            "  - from: Domain",
            "    to: [Other]",
            "    principle: layered");
        string withGlobal = Lines(
            "version: 1",
            "layers:",
            "  Domain:",
            "    namespaces: [\"App.Domain\"]",
            "  Legacy:",
            "    namespaces: [\"<global>\"]",
            "rules:",
            "  - from: Domain",
            "    to: [Legacy]",
            "    principle: layered");

        ImmutableArray<Diagnostic> denied = await DependencyHarness.RunAsync(
            withoutGlobal,
            ("/src/legacy.cs", Legacy),
            ("/src/domain.cs", Domain));
        ImmutableArray<Diagnostic> allowed = await DependencyHarness.RunAsync(
            withGlobal,
            ("/src/legacy.cs", Legacy),
            ("/src/domain.cs", Domain));

        Diagnostic only = Assert.Single(denied);
        Assert.Equal("SYA0001", only.Id, StringComparer.Ordinal);
        Assert.Contains("'App.Domain' uses 'Legacy' ()", MessageOf(only), StringComparison.Ordinal);
        Assert.Empty(allowed);
    }

    [Fact]
    public async Task AnAssemblyAttribute_IsCheckedWithTheEmptySourceNamespaceAsync()
    {
        const string Attribute = "[assembly: App.Infrastructure.Marker]";

        ImmutableArray<Diagnostic> denied = await DependencyHarness.RunAsync(
            _noGlobalLayer,
            ("/src/marker.cs", Marker),
            ("/src/assembly.cs", Attribute));
        ImmutableArray<Diagnostic> allowed = await DependencyHarness.RunAsync(
            _hostLayer,
            ("/src/marker.cs", Marker),
            ("/src/assembly.cs", Attribute));

        Diagnostic only = Assert.Single(denied);
        Assert.Equal("SYA0001", only.Id, StringComparer.Ordinal);
        Assert.StartsWith("'' uses 'App.Infrastructure.MarkerAttribute", MessageOf(only), StringComparison.Ordinal);
        Assert.Contains("(App.Infrastructure), which no rule", MessageOf(only), StringComparison.Ordinal);
        Assert.Equal("/src/assembly.cs", only.Location.GetLineSpan().Path, StringComparer.Ordinal);
        Assert.Empty(allowed);
    }
}
