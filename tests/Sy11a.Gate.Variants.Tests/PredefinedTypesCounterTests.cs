namespace Sy11a.Gate.Variants.Tests;

public sealed class PredefinedTypesCounterTests
{
    private static readonly PredefinedTypesCounter _counter = new();

    [Theory]
    [InlineData("int x = 1;", "predefined|int")]
    [InlineData("string s = null;", "predefined|string")]
    [InlineData("object o = null;", "predefined|object")]
    [InlineData("int a = 1; string b = null;", "predefined|int predefined|string")]
    public void Counts_KeywordTypes_AsPredefined(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Fact]
    public void YieldsNoSite_ForVoid()
        => Assert.Empty(Probe.Sites(_counter, "class C { void M() { } }"));

    [Theory]
    [InlineData("Int32 x = 1;", "framework|Int32")]
    [InlineData("List<Int32> x = null;", "framework|Int32")]
    [InlineData("var t = typeof(String);", "framework|String")]
    [InlineData("Int32? x = null;", "framework|Int32")]
    [InlineData("long z = (Int64)y;", "predefined|long framework|Int64")]
    public void Counts_FrameworkTypes_InTypeOnlyContexts(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("var n = Int32.Parse(s);", "framework|Int32")]
    [InlineData("var e = String.Empty;", "framework|String")]
    public void Counts_FrameworkType_LeftOfMemberAccess_AtTheIdentifier(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("System.Int32 x = 1;", "framework|System.Int32")]
    [InlineData("global::System.String s = null;", "framework|global::System.String")]
    [InlineData("var n = System.Int32.Parse(s);", "framework|System.Int32")]
    public void Counts_SystemQualifiedName_Once_AtTheWholeName(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Fact]
    public void YieldsNoSite_ForANameQualifiedByAnotherType()
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod("Foo.Int32 x = null;")));

    [Theory]
    [InlineData("using X = System.Int32;")]
    [InlineData("using X = int;")]
    public void YieldsNoSite_InsideAUsingDirective(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Theory]
    [InlineData("var n = nameof(Int32);")]
    [InlineData("var n = nameof(int.MaxValue);")]
    public void YieldsNoSite_InsideNameof(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("var r = x?.Single();")]
    [InlineData("var r = Single();")]
    [InlineData("F(Object: 1);")]
    [InlineData("var a = new { String = 1 };")]
    [InlineData("IntPtr p = default;")]
    public void YieldsNoSite_ForNamesThatAreNotTheFrameworkType(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("predefined-types", _counter.Family);
        Assert.Equal(["RCS1013"], _counter.RuleIds);
        Assert.Equal(["framework", "predefined"], _counter.Variants);
    }
}
