using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The unmarked list of <c>pack --diff</c> (0005 step 4 D3), through <see cref="UnmarkedShapeBuilder.ComputeAsync"/> over an in-memory solution. A document
/// always has a syntax tree and a semantic model in a C# project, so the two early returns of the per-file method cannot be reached through the API.
/// </summary>
public sealed class UnmarkedShapeBuilderTests
{
    private const string Root = "/work";

    private const string DomainManifest =
        "version: 1\nlayers:\n  Domain:\n    namespaces: [N]\n    shapes: [aggregate, value-object]\n  Plain:\n    namespaces: [P]\nrules: []\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APublicClassInAShapedLayer_IsListedWithItsNameAndLayerAsync()
    {
        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [Project("namespace N { public class Order { } }")], "App/App.cs");

        PackItem item = Assert.Single(items);
        Assert.Equal("shape/unmarked/T:N.Order", item.Name);
        Assert.Equal("- unmarked in shaped layer Domain: Order", item.Text);
    }

    [Fact]
    public async Task APublicStructAndARecord_AreListedInNameOrderAsync()
    {
        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [Project("namespace N { public record Zed(int A); public struct Amount { } }")], "App/App.cs");

        Assert.Equal(["shape/unmarked/T:N.Amount", "shape/unmarked/T:N.Zed"], items.Select(item => item.Name), StringComparer.Ordinal);
        Assert.Equal(["- unmarked in shaped layer Domain: Amount", "- unmarked in shaped layer Domain: Zed"], items.Select(item => item.Text), StringComparer.Ordinal);
    }

    [Fact]
    public async Task ATypeWithAMarkerInItsOwnBaseList_IsNotListedAsync()
    {
        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [Project("""
            namespace N
            {
                public interface IAggregateRoot { }
                public interface IValueObject { }
                public class Order : IAggregateRoot { }
                public record Money(int A) : IValueObject;
                public class Plain { }
            }
            """),], "App/App.cs");

        PackItem item = Assert.Single(items);
        Assert.Equal("shape/unmarked/T:N.Plain", item.Name);
    }

    [Fact]
    public async Task InternalInterfaceEnumDelegateAndStaticTypes_AreNotListedAsync()
    {
        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [Project("""
            namespace N
            {
                internal class Hidden { }
                public interface IThing { }
                public enum Kind { A }
                public delegate void Handler();
                public static class Helpers { }
            }
            """),], "App/App.cs");

        Assert.Empty(items);
    }

    [Fact]
    public async Task APublicNestedType_IsListedOnlyWhenEveryContainerIsPublicAsync()
    {
        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [Project("""
            namespace N
            {
                public class Outer { public class Inner { } private class Secret { } }
                internal class Closed { public class Inside { } }
            }
            """),], "App/App.cs");

        Assert.Equal(
            ["shape/unmarked/T:N.Outer: - unmarked in shaped layer Domain: Outer", "shape/unmarked/T:N.Outer.Inner: - unmarked in shaped layer Domain: Outer.Inner"],
            items.Select(item => $"{item.Name}: {item.Text}"),
            StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("namespace P { public class A { } }")]
    [InlineData("namespace Q { public class B { } }")]
    [InlineData("public class C { }")]
    public async Task ATypeInALayerWithoutShapes_InNoLayer_OrInTheGlobalNamespace_IsNotListedAsync(string source)
    {
        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [Project(source)], "App/App.cs");

        Assert.Empty(items);
    }

    [Fact]
    public async Task TwoShapedLayersMatchingOneNamespace_GiveOneItemWithSortedLayersAsync()
    {
        const string manifest = "version: 1\nlayers:\n  Values:\n    namespaces: [N]\n    shapes: [value-object]\n  Entities:\n    namespaces: [N]\n    shapes: [aggregate]\nrules: []\n";

        IReadOnlyList<PackItem> items = await RunAsync(manifest, [Project("namespace N { public class Order { } }")], "App/App.cs");

        PackItem item = Assert.Single(items);
        Assert.Equal("- unmarked in shaped layer Entities, Values: Order", item.Text);
    }

    [Fact]
    public async Task PartialPartsAndRepeatedFiles_ListTheTypeOnceAsync()
    {
        const string part1 = "namespace N { public partial class Order { } public partial class Order { } }";
        const string part2 = "namespace N { public partial class Order { } }";
        ProjectSpec project = new("App", IsTest: false, [new SourceFile("A.cs", part1), new SourceFile("B.cs", part2)]);

        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [project], "App/A.cs", "App/B.cs", "App/A.cs");

        Assert.Equal("shape/unmarked/T:N.Order", Assert.Single(items).Name);
    }

    [Fact]
    public async Task AFileOutsideTheSolution_ContributesNothingAsync()
    {
        IReadOnlyList<PackItem> items = await RunAsync(DomainManifest, [Project("namespace N { public class Order { } }")], "App/Other.cs");

        Assert.Empty(items);
    }

    [Fact]
    public async Task WithoutAShapedLayer_TheListIsEmptyAsync()
    {
        IReadOnlyList<PackItem> items = await RunAsync("version: 1\nlayers:\n  Domain:\n    namespaces: [N]\nrules: []\n", [Project("namespace N { public class Order { } }")], "App/App.cs");

        Assert.Empty(items);
    }

    [Fact]
    public async Task ACancelledToken_StopsTheListAsync()
    {
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp("namespace N { public class Order { } }"), Token);
        TouchedSet touched = new([new TouchedFile("App/App.cs", [], [], [], [])], []);

        ArchitectureManifest manifest = RulePassHarness.ParseManifest(DomainManifest);

        OperationCanceledException thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            IReadOnlyList<PackItem> unused = await UnmarkedShapeBuilder.ComputeAsync(touched, solution.Loaded, manifest, Root, cancelled.Token);
            Assert.Empty(unused);
        });
        Assert.Equal(cancelled.Token, thrown.CancellationToken);
    }

    private static ProjectSpec Project(string source) => new("App", IsTest: false, [new SourceFile("App.cs", source)]);

    private static async Task<IReadOnlyList<PackItem>> RunAsync(string manifest, IReadOnlyList<ProjectSpec> projects, params string[] touchedPaths)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(projects, Token);
        TouchedSet touched = new([.. touchedPaths.Select(path => new TouchedFile(path, [], [], [], []))], []);
        ArchitectureManifest parsed = RulePassHarness.ParseManifest(manifest);
        return await UnmarkedShapeBuilder.ComputeAsync(touched, solution.Loaded, parsed, Root, Token);
    }
}
