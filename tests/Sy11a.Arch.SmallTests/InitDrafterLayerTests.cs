using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The layers of the draft (0004 Shape 4 steps 2 and 4): one per source namespace, named after it, collision-free.
/// </summary>
public sealed class InitDrafterLayerTests
{
    [Fact]
    public async Task Draft_HasOneLayerPerSourceNamespace_DotsBecomeDashesAsync()
    {
        DraftOutcome.Ok ok = await Draft.OkAsync(
            "namespace App.Domain { public class Order { } }\nnamespace App.Shared.Money { public class Cents { } }\nnamespace Plain { public class P { } }",
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [("App-Domain", "App.Domain"), ("App-Shared-Money", "App.Shared.Money"), ("Plain", "Plain")],
            ok.Draft.Layers.Select(l => (l.Name, l.Namespace)));
        Assert.Empty(ok.Draft.Rules);
    }

    [Fact]
    public async Task Draft_ReadsFileScopedNamespacesAndNamespacesWithoutTypesAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec("App", IsTest: false,
                [
                    new SourceFile("Scoped.cs", "namespace App.Scoped;\npublic class S { }"),
                    new SourceFile("Empty.cs", "namespace App.Empty { }"),
                ]),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Draft.AssertLayerNames(ok.Draft, "App-Empty", "App-Scoped");
    }

    [Fact]
    public async Task Draft_TheGlobalNamespaceIsTheLayerGlobalAsync()
    {
        DraftOutcome.Ok ok = await Draft.OkAsync(
            "public class G { }\nnamespace N { public class H { public G Field; } }",
            TestContext.Current.CancellationToken);

        Assert.Equal([("N", "N"), ("global", string.Empty)], ok.Draft.Layers.Select(l => (l.Name, l.Namespace)).OrderBy(l => l.Name, StringComparer.Ordinal));
        Assert.Equal(["global"], Draft.RuleOf(ok.Draft, "N").To);
    }

    [Fact]
    public async Task Draft_AnExternalUseOfAGlobalTypeTargetsTheGlobalLayerAsync()
    {
        Microsoft.CodeAnalysis.MetadataReference external = InMemorySolution.Library("Ext", "public class ExtGlobal { }", TestContext.Current.CancellationToken);
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [new ProjectSpec("App", IsTest: false, [new SourceFile("App.cs", "namespace N { public class H { public ExtGlobal Field; } }")], References: [external])],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Assert.Contains(ok.Draft.Layers, l => l.Name is "global" && l.Namespace.Length is 0);
        Assert.Equal(["global"], Draft.RuleOf(ok.Draft, "N").To);
    }

    [Fact]
    public void LayerBuilder_ANameClashGetsASuffixInOrdinalOrderOfTheNamespaces()
    {
        // "A-B" < "A-B-2" < "A.B" (ordinal); "A.B" maps to the taken "A-B", then to the taken "A-B-2", so it ends as "A-B-3".
        SortedSet<string> namespaces = [with(StringComparer.Ordinal), "A.B", "A-B", "A-B-2", string.Empty, "global"];

        IReadOnlyList<LayerSpec> layers = LayerBuilder.Build(namespaces);

        Assert.Equal(
            [("global", string.Empty), ("A-B", "A-B"), ("A-B-2", "A-B-2"), ("A-B-3", "A.B"), ("global-2", "global")],
            layers.Select(l => (l.Name, l.Namespace)));
    }

    [Fact]
    public async Task Draft_NamespacesOfTestProjectsGiveNoLayersAndNoRulesAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec("App", IsTest: false, [new SourceFile("App.cs", "namespace App.Domain { public class Order { } }")]),
                new ProjectSpec("App.Tests", IsTest: true, [new SourceFile("Tests.cs", "namespace App.Domain.Tests { public class OrderTests { public App.Domain.Order O; } }")], ProjectReferences: ["App"]),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Draft.AssertLayerNames(ok.Draft, "App-Domain");
        Assert.Empty(ok.Draft.Rules);
    }

    [Fact]
    public async Task Draft_ANamespaceCycleIsACycleFailureAndNotDebtAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            InMemorySolution.SingleApp("namespace A { public class X { public B.Y Other; } }\nnamespace B { public class Y { public A.X Other; } }"),
            TestContext.Current.CancellationToken);

        DraftOutcome outcome = await InitDrafter.DraftAsync(solution.Loaded, profileMode: false, TestContext.Current.CancellationToken);

        DraftOutcome.CycleFailure failure = Assert.IsType<DraftOutcome.CycleFailure>(outcome);
        Assert.Equal(["A → B → A"], failure.Messages);
    }

    [Fact]
    public async Task Draft_ACycleThroughTheGlobalNamespaceShowsGlobalInTheMessageAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            InMemorySolution.SingleApp("public class G { public N.H Other; }\nnamespace N { public class H { public G Other; } }"),
            TestContext.Current.CancellationToken);

        DraftOutcome outcome = await InitDrafter.DraftAsync(solution.Loaded, profileMode: false, TestContext.Current.CancellationToken);

        DraftOutcome.CycleFailure failure = Assert.IsType<DraftOutcome.CycleFailure>(outcome);
        Assert.Equal(["<global> → N → <global>"], failure.Messages);
    }

    [Fact]
    public async Task Draft_ALongerCycleIsListedFromItsSmallestNamespaceAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            InMemorySolution.SingleApp("namespace A { public class X { public B.Y Next; } }\nnamespace B { public class Y { public C.Z Next; } }\nnamespace C { public class Z { public A.X Next; } }"),
            TestContext.Current.CancellationToken);

        DraftOutcome outcome = await InitDrafter.DraftAsync(solution.Loaded, profileMode: false, TestContext.Current.CancellationToken);

        Assert.Equal(["A → B → C → A"], Assert.IsType<DraftOutcome.CycleFailure>(outcome).Messages);
    }
}
