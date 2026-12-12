namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The "References" section of <c>refs</c> (0005 R-005) in process: one item per reference location with the member that holds it, no declarations, sorted, deduplicated.
/// <c>Acme.Target</c> is used in <c>Uses.cs</c> in a base list, two field declarations and a method (two parameters and a local), and in <c>Another.cs</c>, which sorts before it.
/// </summary>
public sealed class RefsQueryTests
{
    private const string Target = "namespace Acme { public class Target { public static int Count = 1; public int Value; } }\n";

    private const string Mark = "namespace Acme { public sealed class MarkAttribute : System.Attribute { } }\n";

    private const string Another = "namespace Acme { public class Late { public Target T; } }\n";

    private const string Uses =
        "namespace Acme\n"
        + "{\n"
        + "    [Mark]\n"
        + "    public class Derived : Target\n"
        + "    {\n"
        + "        private Target _field;\n"
        + "        private int _size = Target.Count;\n"
        + "        public void Run(Target arg, Target second)\n"
        + "        {\n"
        + "            Target local = arg;\n"
        + "            int unused = local.Value;\n"
        + "        }\n"
        + "    }\n"
        + "}\n";

    private const string Order =
        "namespace Acme\n{\n"
        + "    public class Order\n    {\n"
        + "        public class Inner { }\n"
        + "        public Inner Make() { return null; }\n"
        + "    }\n"
        + "}\n";

    private const string Box = "namespace Acme\n{\n    public class Box<T> { }\n    public class Keeper { public Box<int> Item; }\n}\n";

    private const string Shared = "namespace Shared\n{\n    public class Core { }\n    public class User { public Core Field; }\n}\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Section(string text)
    {
        int start = text.IndexOf("## References\n", StringComparison.Ordinal);
        Assert.True(start >= 0, text);
        return text[start..];
    }

    // App with the sample files and a file it shares with Twin.
    private static ProjectSpec[] Projects()
    {
        SourceFile[] files =
        [
            new("Uses.cs", Uses),
            new("Target.cs", Target),
            new("Mark.cs", Mark),
            new("Another.cs", Another),
            new("Order.cs", Order),
            new("Box.cs", Box),
            new("Lonely.cs", "namespace Acme { public class Lonely { } }\n"),
        ];
        ProjectSpec app = new("App", IsTest: false, [.. files, new SourceFile("../Shared/Shared.cs", Shared)]);
        ProjectSpec twin = new("Twin", IsTest: false, [new SourceFile("../Shared/Shared.cs", Shared)]);
        return [app, twin];
    }

    [Theory]
    [InlineData("T:Acme.Target")]
    [InlineData("Acme.Target")]
    public async Task Refs_ListsEachReferenceWithItsContainingMemberSortedByPathThenLineAsync(string argument)
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string text = await harness.RefsAsync(argument, Token);

        const string run = "M:Acme.Derived.Run(Acme.Target,Acme.Target)";
        Assert.Equal(
            "## References\n"
            + "- App/Another.cs:1 F:Acme.Late.T\n"
            + "- App/Uses.cs:4 T:Acme.Derived\n"
            + "- App/Uses.cs:6 F:Acme.Derived._field\n"
            + "- App/Uses.cs:7 F:Acme.Derived._size\n"
            + "- App/Uses.cs:8 " + run + "\n"
            + "- App/Uses.cs:8 " + run + "\n"
            + "- App/Uses.cs:10 " + run + "\n",
            Section(text));
    }

    [Fact]
    public async Task Refs_TheHeaderIsTheQueryHeaderWithoutABudgetAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string text = await harness.RefsAsync("T:Acme.Target", Token);

        Assert.StartsWith("<!-- sy11a-arch pack ", text, StringComparison.Ordinal);
        Assert.Contains(" | budget none | ", text.Split('\n')[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refs_AnAttributeOnATypeIsFiledUnderThatTypeAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string text = await harness.RefsAsync("T:Acme.MarkAttribute", Token);

        Assert.Equal("## References\n- App/Uses.cs:3 T:Acme.Derived\n", Section(text));
    }

    [Theory]
    [InlineData("Acme.Order.Inner")]
    [InlineData("T:Acme.Order.Inner")]
    public async Task Refs_OfANestedTypeListsItsUseButNotItsDeclarationAsync(string argument)
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string text = await harness.RefsAsync(argument, Token);

        Assert.Equal("## References\n- App/Order.cs:6 M:Acme.Order.Make\n", Section(text));
    }

    [Theory]
    [InlineData("Acme.Box")]
    [InlineData("T:Acme.Box`1")]
    public async Task Refs_OfAGenericTypeListsTheUseOfAConstructedTypeAsync(string argument)
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string text = await harness.RefsAsync(argument, Token);

        Assert.Equal("## References\n- App/Box.cs:4 F:Acme.Keeper.Item\n", Section(text));
    }

    [Fact]
    public async Task Refs_AFileCompiledByTwoProjectsReportsEachLocationOnceAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string text = await harness.RefsAsync("T:Shared.Core", Token);

        Assert.Equal("## References\n- Shared/Shared.cs:4 F:Shared.User.Field\n", Section(text));
    }

    [Fact]
    public async Task Refs_WithNoReferenceSaysSoAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string text = await harness.RefsAsync("Acme.Lonely", Token);

        Assert.Equal("## References\n- no references\n", Section(text));
    }

    [Fact]
    public async Task Refs_PrintsTheSameBytesTwiceAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(QueryHarness.NoRules, Projects(), Token);

        string first = await harness.RefsAsync("T:Acme.Target", Token);
        string second = await harness.RefsAsync("T:Acme.Target", Token);

        Assert.Equal(first, second);
    }
}
