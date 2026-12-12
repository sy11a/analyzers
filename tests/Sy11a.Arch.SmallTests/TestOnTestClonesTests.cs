using Sy11a.Arch.Cli;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The review pack leaves out Type 3 clones whose two sides both lie in test projects (#446): they drowned the production
/// clones in the Advisory and Catalog sections of a real repository.
/// </summary>
public sealed class TestOnTestClonesTests
{
    private const string Repository = "/work";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CloneRow Clone(string first, string second) => new("Type 3", 60, 9, first, 1, 9, second, 1, 9);

    // The production project App and the test project App.Tests, two files each.
    private static ProjectSpec[] Projects()
    {
        return
        [
            new ProjectSpec("App", IsTest: false, [new SourceFile("A.cs", "namespace App { public class A { } }"), new SourceFile("B.cs", "namespace App { public class B { } }")]),
            new ProjectSpec("App.Tests", IsTest: true, [new SourceFile("T1.cs", "namespace App.Tests { public class T1 { } }"), new SourceFile("T2.cs", "namespace App.Tests { public class T2 { } }")]),
        ];
    }

    [Fact]
    public async Task Exclude_DropsOnlyTheClonesWhoseBothSidesAreInTestProjectsAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(Projects(), Token);
        CloneRow testOnTest = Clone("App.Tests/T1.cs", "App.Tests/T2.cs");
        CloneRow productionPair = Clone("App/A.cs", "App/B.cs");
        CloneRow mixed = Clone("App/A.cs", "App.Tests/T1.cs");
        CloneRow mixedReversed = Clone("App.Tests/T1.cs", "App/A.cs");
        CloneRow unknownFile = Clone("App.Tests/T1.cs", "docs/Other.cs");

        IReadOnlyList<CloneRow> kept = TestOnTestClones.Exclude([testOnTest, productionPair, mixed, mixedReversed, unknownFile], solution.Loaded, Repository);

        Assert.Equal<CloneRow>([productionPair, mixed, mixedReversed, unknownFile], kept);
    }

    [Fact]
    public async Task Exclude_ForNoClones_GivesNoClonesAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(Projects(), Token);

        Assert.Empty(TestOnTestClones.Exclude([], solution.Loaded, Repository));
    }
}
