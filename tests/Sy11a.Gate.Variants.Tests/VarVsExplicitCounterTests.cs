namespace Sy11a.Gate.Variants.Tests;

public sealed class VarVsExplicitCounterTests
{
    private static readonly VarVsExplicitCounter _counter = new();

    [Theory]
    [InlineData("var x = 1;", "var|var")]
    [InlineData("int x = 1;", "explicit|int")]
    [InlineData("string s = \"a\";", "explicit|string")]
    [InlineData("bool b = true;", "explicit|bool")]
    [InlineData("bool b = false;", "explicit|bool")]
    [InlineData("char c = 'a';", "explicit|char")]
    [InlineData("var a = 1; int b = 2; var c = 3;", "var|var explicit|int var|var")]
    [InlineData("var s = \"a\";", "var|var")]
    [InlineData("var b = true;", "var|var")]
    [InlineData("var c = 'a';", "var|var")]
    [InlineData("var b = new System.Text.StringBuilder();", "var|var")]
    [InlineData("var x = (int)y;", "var|var")]
    [InlineData("var s = y as string;", "var|var")]
    [InlineData("var a = new int[2];", "var|var")]
    [InlineData("var a = new int[] { 1 };", "var|var")]
    [InlineData("int[,] a = new int[2, 2];", "explicit|int[,]")]
    [InlineData("int[][] a = new int[2][];", "explicit|int[][]")]
    [InlineData("System.Text.StringBuilder b = new System.Text.StringBuilder();", "explicit|System.Text.StringBuilder")]
    [InlineData("System.Collections.Generic.List<int> l = new System.Collections.Generic.List<int>();", "explicit|System.Collections.Generic.List<int>")]
    [InlineData("int x = (int)y;", "explicit|int")]
    [InlineData("string s = y as string;", "explicit|string")]
    [InlineData("int[] a = new int[] { 1, 2 };", "explicit|int[]")]
    [InlineData("int[] a = new int[2];", "explicit|int[]")]
    [InlineData("int a = 1; var b = 2;", "explicit|int var|var")]
    public void Counts_EachVariant_AtTheTypeSpan_InSourceOrder(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("Foo? f = new Foo();", "explicit|Foo?")]
    [InlineData("string? s = \"a\";", "explicit|string?")]
    [InlineData("var f = new Foo(); Foo? g = new Foo();", "var|var explicit|Foo?")]
    [InlineData("Foo? f = new Bar();", "")]
    public void Counts_ANullableAnnotatedLocal_LikeItsVarForm(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("int? n = 1;")]
    [InlineData("bool? b = true;")]
    [InlineData("char? c = 'a';")]
    public void Skips_ANullableKeywordValueType_WhereVarWouldChangeTheType(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("foreach (var i in new int[0]) { }")]
    [InlineData("foreach (int i in new int[0]) { }")]
    [InlineData("foreach (var (a, b) in c) { }")]
    public void Counts_NothingForForeachStatements(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Fact]
    public void Counts_LocalsInsideAForeachBody_ButNotTheForeach()
    {
        string source = Probe.InMethod("int a = 1; foreach (var i in new int[0]) { var b = 2; }");

        Assert.Equal("explicit|int var|var", Probe.Joined(_counter, source));
    }

    [Theory]
    [InlineData("object o = 1;")]
    [InlineData("long l = 1;")]
    [InlineData("double d = 1;")]
    [InlineData("int i = Foo();")]
    [InlineData("int i = a + b;")]
    [InlineData("int i = a;")]
    [InlineData("string s = a;")]
    [InlineData("object o = new System.Text.StringBuilder();")]
    [InlineData("System.Collections.Generic.IList<int> l = new System.Collections.Generic.List<int>();")]
    [InlineData("object o = (string)y;")]
    [InlineData("object o = y as string;")]
    [InlineData("System.Array a = new int[] { 1 };")]
    [InlineData("string s = 1;")]
    [InlineData("int i = \"a\";")]
    [InlineData("bool b = 1;")]
    [InlineData("System.String s = \"a\";")]
    [InlineData("int c = 'a';")]
    public void Skips_ExplicitLocals_WhoseInitializerDoesNotShowTheDeclaredType(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("var x = Foo();")]
    [InlineData("var x = a;")]
    [InlineData("var x = a + b;")]
    [InlineData("var x = 1.5;")]
    [InlineData("var x = 1L;")]
    [InlineData("var x = a.B;")]
    [InlineData("var a = new[] { 1 };")]
    [InlineData("var x = (a);")]
    [InlineData("int[] a = new int[2][];")]
    [InlineData("int[] a = new int[2, 2];")]
    public void Skips_VarLocals_WhoseInitializerDoesNotShowAType(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("var a = new { A = 1 };")]
    [InlineData("var a = new { };")]
    public void Skips_AnonymousObjects(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("const int x = 1;")]
    [InlineData("int a = 1, b = 2;")]
    [InlineData("var a = 1, b = 2;")]
    [InlineData("int x;")]
    [InlineData("string s = null;")]
    [InlineData("int i = default;")]
    [InlineData("var i = default;")]
    [InlineData("var s = null;")]
    [InlineData("System.Collections.Generic.List<int> l = new();")]
    [InlineData("var l = new();")]
    [InlineData("int[] a = [1, 2];")]
    [InlineData("var a = [1, 2];")]
    [InlineData("System.Func<int> f = () => 1;")]
    [InlineData("var f = () => 1;")]
    [InlineData("System.Func<int, int> f = x => x;")]
    [InlineData("System.Func<int> f = delegate { return 1; };")]
    [InlineData("var f = delegate { return 1; };")]
    [InlineData("System.Span<int> s = stackalloc int[2];")]
    [InlineData("System.Span<int> s = stackalloc[] { 1, 2 };")]
    [InlineData("var s = stackalloc int[2];")]
    public void Skips_DeclarationsVarCannotTake(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("var-vs-explicit", _counter.Family);
        Assert.Equal(["IDE0007", "IDE0008"], _counter.RuleIds);
        Assert.Equal(["explicit", "var"], _counter.Variants);
    }
}
