namespace Sy11a.Gate.Variants.Tests;

public sealed class ThisQualificationCounterTests
{
    private const string Members = "int f; static int s; const int K = 1; int P { get; set; } void Run() { } ";

    private static readonly ThisQualificationCounter _counter = new();

    [Theory]
    [InlineData("int M() { return f; }", "none|f")]
    [InlineData("int M() { return this.f; }", "this|this.f")]
    [InlineData("void M() { Run(); }", "none|Run")]
    [InlineData("void M() { this.Run(); }", "this|this.Run")]
    [InlineData("int M() => P;", "none|P")]
    [InlineData("void M() { f = 1; this.f = 2; }", "none|f this|this.f")]
    [InlineData("int M() { return this.f + P; }", "this|this.f none|P")]
    [InlineData("int Q { get { return f; } }", "none|f")]
    [InlineData("int Q => f;", "none|f")]
    [InlineData("C() { f = 1; }", "none|f")]
    [InlineData("void M() { System.Action a = () => f++; }", "none|f")]
    [InlineData("void M() { System.Action a = () => this.f++; }", "this|this.f")]
    [InlineData("void M() { int g = 1; g++; f = g; }", "none|f")]
    public void Counts_EachVariant_AtTheReference_InSourceOrder(string members, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InClass(Members + members)));

    [Theory]
    [InlineData("void M(int f) { this.f = f; }")]
    [InlineData("void M(int f) { f = 1; }")]
    [InlineData("void M() { int f = 1; f++; }")]
    [InlineData("void M() { int f = 1; this.f++; }")]
    [InlineData("void M() { foreach (int f in new int[0]) { } }")]
    [InlineData("void M() { int.TryParse(\"1\", out var f); f++; }")]
    [InlineData("void M() { System.Func<int, int> g = f => f; }")]
    [InlineData("void M() { s = 1; }")]
    [InlineData("int M() { return K; }")]
    [InlineData("static void M() { Run(); }")]
    [InlineData("static int M() { return f; }")]
    [InlineData("string M() { return nameof(f); }")]
    [InlineData("string M() { return nameof(this.f); }")]
    [InlineData("string M() { return nameof(P.ToString); }")]
    [InlineData("object M() { return new D { f = 1 }; }")]
    [InlineData("P M(P p) { return p; }")]
    [InlineData("int M(C other) { return other.f; }")]
    public void Skips_ShadowedStaticAndNonReferenceNames(string members)
        => Assert.Empty(Probe.Sites(_counter, Probe.InClass(Members + members)));

    [Theory]
    [InlineData("int M() { return this.s; }")]
    [InlineData("int M() { return this.K; }")]
    [InlineData("int M() { return this.Missing; }")]
    [InlineData("void M() { this.Missing(); }")]
    [InlineData("int M() { return this.Other.f; }")]
    public void Skips_ThisQualified_NamesThatWouldNotCountWithoutTheQualifier(string members)
        => Assert.Empty(Probe.Sites(_counter, Probe.InClass(Members + members)));

    [Theory]
    [InlineData("void M() { try { } catch (System.Exception f) { f.ToString(); } }")]
    [InlineData("void M() { try { } catch (System.Exception f) { this.f = 1; } }")]
    [InlineData("void M() { var q = from f in new int[0] select f; }")]
    [InlineData("void M() { var q = from x in new int[0] let f = x select f; }")]
    [InlineData("void M() { var q = from x in new int[0] join f in new int[0] on x equals f select x; }")]
    [InlineData("void M() { var q = from x in new int[0] select x into f select f; }")]
    public void Skips_Names_ShadowedByCatchOrQueryVariables(string members)
        => Assert.Empty(Probe.Sites(_counter, Probe.InClass(Members + members)));

    [Theory]
    [InlineData("bool M(object o) { return o is { f.X: 1 }; }")]
    [InlineData("bool M(object o) { return o is { f.X.Y: 1 }; }")]
    public void Skips_TheLeftNameOfAnExtendedPropertyPattern(string members)
        => Assert.Empty(Probe.Sites(_counter, Probe.InClass(Members + members)));

    [Fact]
    public void Counts_ANameOutsideThePatternNextToAnExtendedPropertyPattern()
        => Assert.Equal("none|f", Probe.Joined(_counter, Probe.InClass(Members + "bool M(object o) { f = 1; return o is { f.X: 1 }; }")));

    [Theory]
    [InlineData("void M() { System.Func<int> g = static () => f; }")]
    [InlineData("void M() { System.Func<int> g = static () => this.f; }")]
    [InlineData("void M() { static int L() => f; }")]
    [InlineData("static int Q => f;")]
    [InlineData("static int Q { get { return f; } }")]
    [InlineData("static C() { f = 1; }")]
    [InlineData("static int M() { return this.f; }")]
    public void Skips_StaticBodies(string members)
        => Assert.Empty(Probe.Sites(_counter, Probe.InClass(Members + members)));

    [Fact]
    public void Skips_Names_ThatAreInstanceMembersOnlyOfAnotherType()
    {
        const string source = "class A { int f; int M() => f; } class B { static int f; int M() => f; } class D { int M() => f; }";

        Assert.Equal("none|f", Probe.Joined(_counter, source));
    }

    [Fact]
    public void Skips_Names_OfTheOuterType_InsideANestedType()
        => Assert.Empty(Probe.Sites(_counter, "class Outer { int f; class Inner { int M() { return f; } } }"));

    [Fact]
    public void Skips_ThisQualified_OuterNames_InsideANestedType()
        => Assert.Empty(Probe.Sites(_counter, "class Outer { int f; class Inner { int M() { return this.f; } } }"));

    [Fact]
    public void Counts_NamesOfTheNearestType_InsideANestedType()
    {
        const string source = "class Outer { int f; class Inner { int f; int M() { return f + this.f; } } }";

        Assert.Equal("none|f this|this.f", Probe.Joined(_counter, source));
    }

    [Fact]
    public void Keeps_ASeparateLocalSet_PerBody()
    {
        string source = Probe.InClass(Members + "int M1() { int f = 1; return f; } int M2() { return f; }");

        Assert.Equal("none|f", Probe.Joined(_counter, source));
    }

    [Fact]
    public void Keeps_ASeparateLocalSet_PerAccessor()
    {
        string source = Probe.InClass(Members + "int Q { get { int f = 1; return f; } set { f = value; } }");

        Assert.Equal("none|f", Probe.Joined(_counter, source));
    }

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("this-qualification", _counter.Family);
        Assert.Empty(_counter.RuleIds);
        Assert.Equal(["none", "this"], _counter.Variants);
    }
}
