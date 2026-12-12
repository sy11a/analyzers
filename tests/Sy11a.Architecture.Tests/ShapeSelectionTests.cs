using static Sy11a.Architecture.Tests.ManifestHarness;
using static Sy11a.Architecture.Tests.ShapeHarness;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Which types the shape rules look at, and when they do not run at all: the layer, the marker, the manifest and the project (0005 step 4, R-031, S-5).
/// </summary>
public sealed class ShapeSelectionTests
{
    private const string Shapes = "[aggregate, value-object]";

    private const string Violations = """
        using System.Collections.Generic;
        namespace N;
        public class Plain
        {
            public int Settable { get; set; }
            public List<string> Items { get; set; } = new();
        }
        """;

    // One finding for each of the two markers when a layer lists both shapes.
    private const string OrderAndMoney = """
        namespace N;
        public class Order : IAggregateRoot { public int Settable { get; set; } }
        public class Money : IValueObject { }
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The summaries of the run of the source, ordinally sorted (none: nothing is reported).
    private static async Task<string[]> SummariesAsync(
        string yaml,
        string source,
        IReadOnlyDictionary<string, string>? properties = null,
        params string[] moreSources)
        => Summaries(await ShapeHarness.RunAsync(yaml, source, Token, properties, moreSources));

    // ---- types ----

    [Fact]
    public async Task AnUnmarkedTypeInAShapedLayer_GetsNothingAsync()
    {
        string[] found = await SummariesAsync(Manifest(Shapes), Violations);

        Assert.Empty(found);
    }

    [Fact]
    public async Task AMarkedTypeOutsideEveryShapedLayer_GetsNothingAsync()
    {
        const string Source = """
            using N;
            namespace Outside;
            public class Order : IAggregateRoot { public int Settable { get; set; } }
            public class Money : IValueObject { }
            """;

        string[] found = await SummariesAsync(Manifest(Shapes), Source);

        Assert.Empty(found);
    }

    [Fact]
    public async Task ALayerWithoutShapes_GetsNothingAsync()
    {
        string yaml = Lines(
            "version: 1",
            "layers:",
            "  Domain:",
            "    namespaces: [N]",
            "  Elsewhere:",
            "    namespaces: [Other]",
            "    shapes: [aggregate, value-object]",
            "rules: []");

        string[] found = await SummariesAsync(yaml, OrderAndMoney);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("[value-object]", "namespace N; public class Order : IAggregateRoot { public int Settable { get; set; } }")]
    [InlineData("[aggregate]", "namespace N; public class Money : IValueObject { }")]
    public async Task AMarkerWhoseShapeTheLayerDoesNotList_GetsNothingAsync(string shapes, string source)
    {
        string[] found = await SummariesAsync(Manifest(shapes), source);

        Assert.Empty(found);
    }

    [Fact]
    public async Task AMarkerInheritedOnlyThroughABaseClass_DoesNotCountAsync()
    {
        const string Source = """
            namespace N;
            public class Base : IAggregateRoot { }
            public class Derived : Base { public int Settable { get; set; } }
            """;

        string[] found = await SummariesAsync(Manifest(Shapes), Source);

        Assert.Empty(found);
    }

    [Fact]
    public async Task AMarkerInAnyNamespace_CountsAsync()
    {
        const string Source = """
            namespace N;
            public class Order : Elsewhere.Markers.IAggregateRoot { public int Settable { get; set; } }
            """;

        string[] found = await SummariesAsync(
            Manifest("[aggregate]"),
            Source,
            properties: null,
            moreSources: ["namespace Elsewhere.Markers { public interface IAggregateRoot { } }"]);

        Assert.Equal(Sorted("SYA0203 Settable"), found);
    }

    [Fact]
    public async Task ANestedMarkedType_CountsAsync()
    {
        const string Source = """
            namespace N;
            public class Outer
            {
                public int Free { get; set; }
                public class Inner : IAggregateRoot { public int Settable { get; set; } }
            }
            """;

        string[] found = await SummariesAsync(Manifest("[aggregate]"), Source);

        Assert.Equal(Sorted("SYA0203 Settable"), found);
    }

    [Fact]
    public async Task TheCombinedShapesOfTwoMatchingLayers_BothApplyAsync()
    {
        string yaml = Lines(
            "version: 1",
            "layers:",
            "  Entities:",
            "    namespaces: [N]",
            "    shapes: [aggregate]",
            "  Values:",
            "    namespaces: [N]",
            "    shapes: [value-object]",
            "rules: []");

        string[] found = await SummariesAsync(yaml, OrderAndMoney);

        Assert.Equal(Sorted("SYA0203 Settable", "SYA0201 Money"), found);
    }

    [Fact]
    public async Task ATypeWithBothMarkers_GetsBothRuleSetsAsync()
    {
        const string Source = """
            using System.Collections.Generic;
            namespace N;
            public class Both : IAggregateRoot, IValueObject
            {
                public List<string> Items { get; set; } = new();
            }
            """;

        string[] found = await SummariesAsync(Manifest(Shapes), Source);

        Assert.Equal(Sorted("SYA0201 Both", "SYA0202 Items", "SYA0203 Items", "SYA0204 Items"), found);
    }

    // ---- the gate ----

    [Fact]
    public async Task AnInvalidManifest_GivesOnlySya0901Async()
    {
        string yaml = Lines("version: 1", "layers:", "  Domain:", "    namespaces: [N]", "    shapes: [agregate]", "rules: []");

        string[] found = await SummariesAsync(yaml, OrderAndMoney);

        Assert.Equal(Sorted("SYA0901 architecture.yaml"), found);
        Assert.Equal(
            "the pattern catalog has no entry 'agregate'; shapes take only aggregate or value-object" + FixClauses.Sya0901,
            MessageOf(Assert.Single(await ShapeHarness.RunAsync(yaml, OrderAndMoney, Token))),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task AnInvalidShapeDebt_GivesOnlySya0901Async()
    {
        const string Source = """
            namespace N;
            public class Money : IValueObject { }
            """;

        string[] found = await SummariesAsync(Manifest(Shapes, Entry(Project, "T:N.Money", "SYA0105")), Source);

        Assert.Equal(Sorted("SYA0901 architecture.yaml"), found);
    }

    [Theory]
    [InlineData("build_property.IsTestProject")]
    [InlineData("build_property.IsTestingPlatformApplication")]
    public async Task ATestProject_GetsNothingAsync(string property)
    {
        string[] found = await SummariesAsync(
            Manifest(Shapes, Entry(Project, "T:N.Gone", "SYA0201")),
            OrderAndMoney,
            DependencyHarness.Properties(property, "true"));

        Assert.Empty(found);
    }

    [Fact]
    public async Task GeneratedCode_IsSkippedAsync()
    {
        string[] found = await SummariesAsync(Manifest(Shapes), "// <auto-generated>\n// made by a tool\n// </auto-generated>\n" + OrderAndMoney);

        Assert.Empty(found);
    }
}
