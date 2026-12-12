namespace Sy11a.Gate.Variants.Tests;

public sealed class ExpressionBodiesCounterTests
{
    private static readonly ExpressionBodiesCounter _counter = new();

    [Theory]
    [InlineData("int M() { return 1; }", "block|M")]
    [InlineData("int M() => 1;", "expression|M")]
    [InlineData("void M() { Run(); }", "block|M")]
    [InlineData("void M() { throw new System.InvalidOperationException(); }", "block|M")]
    [InlineData("void M() => Run();", "expression|M")]
    [InlineData("int A() => 1; int B() { return 2; }", "expression|A block|B")]
    [InlineData("void M() { int L() { return 1; } L(); }", "block|L")]
    [InlineData("void M() { int L() => 1; L(); }", "expression|L")]
    [InlineData("public static C operator +(C a, C b) { return a; }", "block|+")]
    [InlineData("public static C operator +(C a, C b) => a;", "expression|+")]
    [InlineData("public static implicit operator int(C c) { return 1; }", "block|implicit")]
    [InlineData("public static explicit operator int(C c) => 1;", "expression|explicit")]
    [InlineData("int P { get { return 1; } }", "block|P")]
    [InlineData("int P { get => 1; }", "expression|P")]
    [InlineData("int P => 1;", "expression|P")]
    [InlineData("int this[int i] { get { return i; } }", "block|this")]
    [InlineData("int this[int i] => i;", "expression|this")]
    public void Counts_EachVariant_AtTheMemberToken_InSourceOrder(string members, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InClass(members)));

    [Theory]
    [InlineData("int M() { var a = 1; return a; }")]
    [InlineData("void M() { Run(); Run(); }")]
    [InlineData("void M() { }")]
    [InlineData("void M() { return; }")]
    [InlineData("void M() { if (a) { Run(); } }")]
    [InlineData("static extern int M();")]
    [InlineData("partial void M();")]
    [InlineData("int P { get; }")]
    [InlineData("int P { get; set; }")]
    [InlineData("int P { get; init; }")]
    [InlineData("int P { get { return 1; } set { Run(); } }")]
    [InlineData("int P { set { Run(); } }")]
    [InlineData("int P { set => Run(); }")]
    [InlineData("int P { get { var a = 1; return a; } }")]
    [InlineData("int this[int i] { get { return i; } set { Run(); } }")]
    [InlineData("int this[int i] { set { Run(); } }")]
    public void Skips_MembersThatAreNotConvertible(string members)
        => Assert.Empty(Probe.Sites(_counter, Probe.InClass(members)));

    [Theory]
    [InlineData("abstract class C { public abstract int M(); }")]
    [InlineData("abstract class C { public abstract int P { get; } }")]
    [InlineData("interface I { int M(); int P { get; } }")]
    public void Skips_AbstractAndInterfaceMembers(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("expression-bodies", _counter.Family);
        Assert.Equal(["RCS1016"], _counter.RuleIds);
        Assert.Equal(["block", "expression"], _counter.Variants);
    }
}
