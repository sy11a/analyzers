using System.Collections.Immutable;
using System.Globalization;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;
using static Sy11a.Arch.Tests.RulePassHarness;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Ca, Ce, I, A and D per project and per manifest module (0004 R-030), computed in memory.
/// </summary>
public sealed class ArchMetricsTests
{
    private const string Data =
        "namespace Acme.Data\n{\n"
        + "    public interface IStore { }\n"
        + "    public abstract class StoreBase { }\n"
        + "    public class MemStore : StoreBase, IStore { }\n"
        + "    public static class Clock { public static int Now() => 1; }\n"
        + "}\n";

    // Uses IStore and Clock (Service) and MemStore (Worker): three own types of Data; the BCL types do not count.
    private const string Core =
        "namespace Acme.Core\n{\n"
        + "    public class Service\n    {\n"
        + "        public Acme.Data.IStore Store = null!;\n"
        + "        public int Tick() => Acme.Data.Clock.Now();\n"
        + "    }\n"
        + "    public class Worker\n    {\n"
        + "        public Acme.Data.MemStore Memory = null!;\n"
        + "        public System.Text.StringBuilder Text = null!;\n"
        + "        public string Name = string.Empty;\n"
        + "    }\n"
        + "}\n";

    private const string Api =
        "namespace Acme.Api\n{\n"
        + "    public class Endpoint { public Acme.Core.Service Service = null!; }\n"
        + "    public abstract class Handler { public Acme.Core.Worker Worker = null!; public Acme.Core.Service Service = null!; }\n"
        + "    public class Idle { }\n"
        + "}\n";

    private const string AllModules =
        "version: 1\nmodules:\n  Storage: [\"Acme.Data.*\"]\n  Logic: [\"Acme.Core.*\"]\n  Edge: [\"Acme.Api.*\"]\nrules: []\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IReadOnlyList<ProjectSpec> Chain() => [Project("Data", Data), Project("Core", Core, "Data"), Project("Api", Api, "Core", "Data")];

    private static async Task<UseBasedMetrics.Report> ComputeAsync(string yaml, params ProjectSpec[] specs)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, Token);
        ImmutableArray<ManifestModule> modules = ParseManifest(yaml).Modules;
        return UseBasedMetrics.Compute(solution.Loaded, modules, Token);
    }

    private static UseBasedMetrics.Row RowOf(IReadOnlyList<UseBasedMetrics.Row> rows, string unit)
        => Assert.Single(rows, r => string.Equals(r.Unit, unit, StringComparison.Ordinal));

    private static void AssertRow(UseBasedMetrics.Row row, int types, int abstractTypes, int ca, int ce, double? instability, double? abstractness, double? distance)
    {
        Assert.Equal((types, abstractTypes, ca, ce), (row.NamedTypes, row.AbstractTypes, row.Ca, row.Ce));
        AssertNumber(instability, row.Instability);
        AssertNumber(abstractness, row.Abstractness);
        AssertNumber(distance, row.Distance);
    }

    private static void AssertNumber(double? expected, double? actual)
    {
        Assert.Equal(expected is null, actual is null);
        Assert.Equal(expected ?? 0.0, actual ?? 0.0, precision: 2);
    }

    [Fact]
    public async Task Compute_AChainOfThreeProjectsHasTheExpectedNumbersAndIsSortedByDistanceAsync()
    {
        UseBasedMetrics.Report report = await ComputeAsync(AllModules, [.. Chain()]);

        Assert.Equal(["Data", "Core", "Api"], report.Projects.Select(r => r.Unit), StringComparer.Ordinal);
        AssertRow(RowOf(report.Projects, "Data"), types: 4, abstractTypes: 2, ca: 2, ce: 0, instability: 0.0, abstractness: 0.5, distance: 0.5);
        AssertRow(RowOf(report.Projects, "Core"), types: 2, abstractTypes: 0, ca: 2, ce: 3, instability: 0.6, abstractness: 0.0, distance: 0.4);
        AssertRow(RowOf(report.Projects, "Api"), types: 3, abstractTypes: 1, ca: 0, ce: 2, instability: 1.0, abstractness: 1.0 / 3.0, distance: 1.0 / 3.0);
    }

    [Fact]
    public async Task Compute_ModulesOverTheSameChainHaveTheSameNumbersAsync()
    {
        UseBasedMetrics.Report report = await ComputeAsync(AllModules, [.. Chain()]);

        Assert.Equal(["Storage", "Logic", "Edge"], report.Modules.Select(r => r.Unit), StringComparer.Ordinal);
        AssertRow(RowOf(report.Modules, "Storage"), types: 4, abstractTypes: 2, ca: 2, ce: 0, instability: 0.0, abstractness: 0.5, distance: 0.5);
        AssertRow(RowOf(report.Modules, "Logic"), types: 2, abstractTypes: 0, ca: 2, ce: 3, instability: 0.6, abstractness: 0.0, distance: 0.4);
        AssertRow(RowOf(report.Modules, "Edge"), types: 3, abstractTypes: 1, ca: 0, ce: 2, instability: 1.0, abstractness: 1.0 / 3.0, distance: 1.0 / 3.0);
    }

    [Fact]
    public async Task Compute_ATypeInNoModuleStillCountsTowardCaOfTheModuleItUsesAsync()
    {
        const string Yaml = "version: 1\nmodules:\n  Storage: [\"Acme.Data.*\"]\n  Logic: [\"Acme.Core.*\"]\nrules: []\n";

        UseBasedMetrics.Report report = await ComputeAsync(Yaml, [.. Chain()]);

        Assert.DoesNotContain(report.Modules, r => string.Equals(r.Unit, "Edge", StringComparison.Ordinal));
        UseBasedMetrics.Row logic = RowOf(report.Modules, "Logic");
        Assert.Equal((2, 3), (logic.Ca, logic.Ce));
    }

    [Fact]
    public async Task Compute_TwoModulesOfOneProjectCountEachOthersTypesAsync()
    {
        const string Source =
            "namespace Acme.A { public class X { public Acme.B.Y Y = null!; } }\n"
            + "namespace Acme.B { public class Y { } }\n";
        const string Yaml = "version: 1\nmodules:\n  A: [\"Acme.A\"]\n  B: [\"Acme.B\"]\nrules: []\n";

        UseBasedMetrics.Report report = await ComputeAsync(Yaml, Project("App", Source));

        AssertRow(RowOf(report.Modules, "A"), types: 1, abstractTypes: 0, ca: 0, ce: 1, instability: 1.0, abstractness: 0.0, distance: 0.0);
        AssertRow(RowOf(report.Modules, "B"), types: 1, abstractTypes: 0, ca: 1, ce: 0, instability: 0.0, abstractness: 0.0, distance: 1.0);
        UseBasedMetrics.Row project = RowOf(report.Projects, "App");
        Assert.Equal((0, 0), (project.Ca, project.Ce));
    }

    [Fact]
    public async Task Compute_AUnitWithNoUsesHasNoInstabilityAndNoDistanceAndAUnitWithNoTypesHasNoAbstractnessAsync()
    {
        UseBasedMetrics.Report report = await ComputeAsync(
            "version: 1\nrules: []\n",
            Project("Data", Data),
            Project("Core", Core, "Data"),
            Project("Lonely", "namespace Acme.Lonely { public class Alone { } }"),
            Project("Empty", string.Empty));

        AssertRow(RowOf(report.Projects, "Lonely"), types: 1, abstractTypes: 0, ca: 0, ce: 0, instability: null, abstractness: 0.0, distance: null);
        AssertRow(RowOf(report.Projects, "Empty"), types: 0, abstractTypes: 0, ca: 0, ce: 0, instability: null, abstractness: null, distance: null);
        Assert.Equal(["Data", "Core", "Empty", "Lonely"], report.Projects.Select(r => r.Unit), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Compute_InterfacesAndAbstractClassesAreAbstractAndStaticClassesAreConcreteAsync()
    {
        const string Source =
            "namespace Acme\n{\n"
            + "    public interface IA { }\n"
            + "    public abstract class B { }\n"
            + "    public static class C { }\n"
            + "    public sealed class D { }\n"
            + "    public struct E { }\n"
            + "}\n";

        UseBasedMetrics.Report report = await ComputeAsync("version: 1\nrules: []\n", Project("App", Source));

        AssertRow(RowOf(report.Projects, "App"), types: 5, abstractTypes: 2, ca: 0, ce: 0, instability: null, abstractness: 0.4, distance: null);
    }

    [Fact]
    public async Task Compute_AUseInsideAMethodBodyIsAttributedToTheTypeThatContainsItAsync()
    {
        const string Clock = "namespace Acme.Data { public static class Clock { public static int Now() => 1; } }";
        const string Caller = "namespace Acme.Core { public class Caller { public int Run() => Acme.Data.Clock.Now(); } }";

        UseBasedMetrics.Report report = await ComputeAsync("version: 1\nrules: []\n", Project("Data", Clock), Project("Core", Caller, "Data"));

        UseBasedMetrics.Row data = RowOf(report.Projects, "Data");
        UseBasedMetrics.Row core = RowOf(report.Projects, "Core");
        Assert.Equal((1, 0), (data.Ca, data.Ce));
        Assert.Equal((0, 1), (core.Ca, core.Ce));
    }

    [Fact]
    public async Task Compute_AUseInANestedTypeIsAttributedToTheNestedTypeAsync()
    {
        const string Plain = "namespace Acme.Data { public class Plain { } }";
        const string Nested =
            "namespace Acme.Core\n{\n"
            + "    public class Outer\n    {\n"
            + "        public Acme.Data.Plain A = null!;\n"
            + "        public class Inner { public Acme.Data.Plain B = null!; }\n"
            + "    }\n"
            + "}\n";

        UseBasedMetrics.Report report = await ComputeAsync("version: 1\nrules: []\n", Project("Data", Plain), Project("Core", Nested, "Data"));

        UseBasedMetrics.Row data = RowOf(report.Projects, "Data");
        UseBasedMetrics.Row core = RowOf(report.Projects, "Core");
        Assert.Equal(2, data.Ca);
        Assert.Equal(1, core.Ce);
    }

    [Fact]
    public async Task Render_ShowsTwoDecimalsAndADashForMissingNumbersAsync()
    {
        UseBasedMetrics.Report report = await ComputeAsync(
            "version: 1\nrules: []\n",
            [.. Chain(), Project("Lonely", "namespace Acme.Lonely { public class Alone { } }")]);

        string markdown = ReportHarness.RenderMetrics(report).ReplaceLineEndings("\n");

        Assert.Contains("| Project | Types | Abstract | Ca | Ce | I | A | D |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Data | 4 | 2 | 2 | 0 | 0.00 | 0.50 | 0.50 |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Core | 2 | 0 | 2 | 3 | 0.60 | 0.00 | 0.40 |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Lonely | 1 | 0 | 0 | 0 | - | 0.00 | - |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("BCL and package types do not count", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("global::", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Render_UsesTheInvariantCultureWhateverTheCurrentCultureIsAsync()
    {
        UseBasedMetrics.Report report = await ComputeAsync("version: 1\nrules: []\n", [.. Chain()]);
        CultureInfo original = CultureInfo.CurrentCulture;
        string markdown;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("1,5", 1.5.ToString(CultureInfo.CurrentCulture));
            markdown = ReportHarness.RenderMetrics(report);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        Assert.Contains("| Core | 2 | 0 | 2 | 3 | 0.60 | 0.00 | 0.40 |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("0,", markdown, StringComparison.Ordinal);
    }
}
