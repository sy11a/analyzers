using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The shared symbol resolver of <c>similar</c> and <c>refs</c> (0005 plan Shape 2): documentation ids and fully qualified names, one symbol or unknown or ambiguous.
/// <c>App</c> and <c>Other</c> both compile <c>Shared/Shared.cs</c>; <c>Acme.Dup</c> is a class in <c>App</c> and <c>Acme.Dup&lt;T&gt;</c> in <c>Other</c>.
/// </summary>
public sealed class SymbolResolverTests
{
    private const string Order =
        "namespace Acme\n{\n"
        + "    public class Order\n    {\n"
        + "        public int Total;\n"
        + "        public void Place() { }\n"
        + "        public void Place(int count) { }\n"
        + "        public class Inner { }\n"
        + "    }\n"
        + "    public class Box<T> { }\n"
        + "    public class Dup { }\n"
        + "}\n";

    private const string Shared = "namespace Shared\n{\n    public class Core { }\n}\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // App and Other, each with its own types and a file they share.
    private static ProjectSpec[] Projects()
    {
        ProjectSpec app = new("App", IsTest: false, [new SourceFile("Order.cs", Order), new SourceFile("../Shared/Shared.cs", Shared)]);
        ProjectSpec other = new("Other", IsTest: false, [new SourceFile("Dup.cs", "namespace Acme { public class Dup<T> { } }\n"), new SourceFile("../Shared/Shared.cs", Shared)]);
        return [app, other];
    }

    private static string IdOf(SymbolOutcome outcome)
        => Assert.IsType<SymbolOutcome.Resolved>(outcome).Symbol.GetDocumentationCommentId()!;

    [Theory]
    [InlineData("T:Acme.Order", "T:Acme.Order")]
    [InlineData("M:Acme.Order.Place(System.Int32)", "M:Acme.Order.Place(System.Int32)")]
    [InlineData("F:Acme.Order.Total", "F:Acme.Order.Total")]
    [InlineData("Acme.Order", "T:Acme.Order")]
    [InlineData("Acme.Order.Inner", "T:Acme.Order.Inner")]
    [InlineData("T:Acme.Order.Inner", "T:Acme.Order.Inner")]
    [InlineData("Acme.Order.Total", "F:Acme.Order.Total")]
    [InlineData("Acme.Box", "T:Acme.Box`1")]
    [InlineData("T:Acme.Box`1", "T:Acme.Box`1")]
    public async Task Resolve_FindsOneSymbolByDocumentationIdOrQualifiedNameAsync(string argument, string expectedId)
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        Assert.Equal(expectedId, IdOf(harness.Resolve(argument, Token)));
    }

    [Theory]
    [InlineData("T:Shared.Core")]
    [InlineData("Shared.Core")]
    public async Task Resolve_TheSameIdInTwoProjectsIsOneSymbolAsync(string argument)
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        Assert.Equal("T:Shared.Core", IdOf(harness.Resolve(argument, Token)));
    }

    [Fact]
    public async Task Resolve_OverloadsAreAmbiguousWithTheSortedIdsAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        SymbolOutcome.Ambiguous ambiguous = Assert.IsType<SymbolOutcome.Ambiguous>(harness.Resolve("Acme.Order.Place", Token));

        Assert.Equal("Acme.Order.Place", ambiguous.Argument);
        Assert.Equal(["M:Acme.Order.Place", "M:Acme.Order.Place(System.Int32)"], ambiguous.CandidateIds);
    }

    [Fact]
    public async Task Resolve_OneNameInTwoProjectsWithDifferentIdsIsAmbiguousAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        SymbolOutcome.Ambiguous ambiguous = Assert.IsType<SymbolOutcome.Ambiguous>(harness.Resolve("Acme.Dup", Token));

        Assert.Equal(["T:Acme.Dup", "T:Acme.Dup`1"], ambiguous.CandidateIds);
    }

    [Theory]
    [InlineData("Acme.Nope")]
    [InlineData("T:Acme.Nope")]
    [InlineData("Acme.Order.Nope")]
    [InlineData("System.String")]
    [InlineData("T:System.String")]
    public async Task Resolve_ASymbolThatIsNotDeclaredInTheSolutionSourceIsUnknownAsync(string argument)
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        SymbolOutcome.Unknown unknown = Assert.IsType<SymbolOutcome.Unknown>(harness.Resolve(argument, Token));

        Assert.Equal(argument, unknown.Argument);
    }
}
