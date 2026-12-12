namespace Sy11a.Gate.Variants.Tests;

public sealed class BracesCounterTests
{
    private static readonly BracesCounter _counter = new();

    [Theory]
    [InlineData("if (a) { b(); }", "always|if")]
    [InlineData("if (a) b();", "omitted|if")]
    [InlineData("if (a) b(); else c();", "omitted|if omitted|else")]
    [InlineData("if (a) { b(); } else { c(); }", "always|if always|else")]
    [InlineData("if (a) b(); else { c(); }", "omitted|if always|else")]
    [InlineData("for (;;) a();", "omitted|for")]
    [InlineData("for (;;) { a(); }", "always|for")]
    [InlineData("foreach (var x in y) a();", "omitted|foreach")]
    [InlineData("foreach (var x in y) { a(); }", "always|foreach")]
    [InlineData("foreach (var (x, z) in y) a();", "omitted|foreach")]
    [InlineData("foreach (var (x, z) in y) { a(); }", "always|foreach")]
    [InlineData("while (a) b();", "omitted|while")]
    [InlineData("while (a) { b(); }", "always|while")]
    [InlineData("do a(); while (b);", "omitted|do")]
    [InlineData("do { a(); } while (b);", "always|do")]
    [InlineData("using (a) b();", "omitted|using")]
    [InlineData("using (a) { b(); }", "always|using")]
    [InlineData("lock (a) b();", "omitted|lock")]
    [InlineData("lock (a) { b(); }", "always|lock")]
    [InlineData("unsafe { fixed (int* p = q) a(); }", "omitted|fixed")]
    [InlineData("unsafe { fixed (int* p = q) { a(); } }", "always|fixed")]
    [InlineData("while (a) b(); if (c) { d(); } for (;;) d();", "omitted|while always|if omitted|for")]
    public void Counts_EachVariant_AtTheOwningKeyword_InSourceOrder(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("if (a) b(); else if (c) d();", "omitted|if omitted|if")]
    [InlineData("if (a) { b(); } else if (c) { d(); } else { e(); }", "always|if always|if always|else")]
    [InlineData("using (a) using (b) c();", "omitted|using")]
    [InlineData("using (a) using (b) { c(); }", "always|using")]
    [InlineData("using (a) using (b) using (c) { d(); }", "always|using")]
    [InlineData("unsafe { fixed (int* p = q) fixed (int* r = q) a(); }", "omitted|fixed")]
    [InlineData("unsafe { fixed (int* p = q) fixed (int* r = q) { a(); } }", "always|fixed")]
    public void Skips_ElseIf_AndStackedUsingsAndFixeds(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("if (a) { }")]
    [InlineData("if (a) { b(); c(); }")]
    [InlineData("if (a) { int x = 1; }")]
    [InlineData("if (a) { var x = b(); }")]
    [InlineData("if (a) { int L() => 1; }")]
    [InlineData("if (a) { L: b(); }")]
    [InlineData("for (;;) { }")]
    [InlineData("foreach (var x in y) { }")]
    [InlineData("foreach (var x in y) { var z = x; }")]
    [InlineData("foreach (var (x, z) in y) { }")]
    [InlineData("while (a) { }")]
    [InlineData("while (a) { b(); c(); }")]
    [InlineData("do { } while (b);")]
    [InlineData("do { int x = 1; } while (b);")]
    [InlineData("using (a) { }")]
    [InlineData("using (a) { var x = b(); }")]
    [InlineData("lock (a) { }")]
    [InlineData("lock (a) { b(); c(); }")]
    [InlineData("unsafe { fixed (int* p = q) { } }")]
    [InlineData("unsafe { fixed (int* p = q) { int x = 1; } }")]
    public void Skips_BracedBlocksThatCannotLoseTheirBraces(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("if (a) { b(); c(); } else d();", "omitted|else")]
    [InlineData("if (a) { b(); } else { }", "always|if")]
    [InlineData("if (a) { } else { b(); }", "always|else")]
    public void Skips_OnlyTheBlockThatCannotLoseItsBraces_NotTheOtherClause(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("if (a) { if (b) c(); } else d();", "omitted|if omitted|else")]
    [InlineData("if (a) { if (b) c(); } else { d(); }", "omitted|if always|else")]
    [InlineData("if (a) { if (b) c(); else d(); } else e();", "always|if omitted|if omitted|else omitted|else")]
    [InlineData("if (a) { if (b) c(); }", "always|if omitted|if")]
    [InlineData("if (a) { while (b) c(); } else d();", "always|if omitted|while omitted|else")]
    public void Skips_AnIfWhoseBraceRemovalWouldMoveTheElse(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("if (a) { while (b) if (c) d(); } else e();", "omitted|while omitted|if omitted|else")]
    [InlineData("if (a) { foreach (var i in y) if (c) d(); } else e();", "omitted|foreach omitted|if omitted|else")]
    [InlineData("if (a) { for (;;) if (c) d(); } else e();", "omitted|for omitted|if omitted|else")]
    [InlineData("if (a) { lock (y) if (c) d(); } else e();", "omitted|lock omitted|if omitted|else")]
    [InlineData("if (a) { using (y) if (c) d(); } else e();", "omitted|using omitted|if omitted|else")]
    [InlineData("if (a) { if (b) c(); else if (d) e(); } else f();", "omitted|if omitted|if omitted|else")]
    [InlineData("if (a) { if (b) c(); else while (d) if (e) f(); } else g();", "omitted|if omitted|else omitted|while omitted|if omitted|else")]
    [InlineData("if (x) while (y) { if (c) d(); } else e();", "omitted|if omitted|if omitted|else")]
    [InlineData("if (x) if (y) a(); else { if (c) d(); } else e();", "omitted|if omitted|if omitted|if omitted|else")]
    public void Skips_ABlockWhoseTrailingStatementChainEndsInAnElselessIfBeforeAnElse(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("while (y) { if (c) d(); }", "always|while omitted|if")]
    [InlineData("if (a) { while (b) { if (c) d(); } } else e();", "always|if always|while omitted|if omitted|else")]
    [InlineData("if (a) { do { if (c) d(); } while (b); } else e();", "always|if always|do omitted|if omitted|else")]
    public void Counts_ABlockWhoseTrailingChainCannotCaptureAnElse(string body, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InMethod(body)));

    [Theory]
    [InlineData("a();")]
    [InlineData("{ a(); }")]
    [InlineData("using var x = a();")]
    [InlineData("switch (a) { default: break; }")]
    public void Yields_NoSite_ForOtherStatements(string body)
        => Assert.Empty(Probe.Sites(_counter, Probe.InMethod(body)));

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("braces", _counter.Family);
        Assert.Equal(["IDE0011", "RCS1002", "RCS1002FadeOut", "RCS1004", "RCS1004FadeOut"], _counter.RuleIds);
        Assert.Equal(["always", "omitted"], _counter.Variants);
    }
}
