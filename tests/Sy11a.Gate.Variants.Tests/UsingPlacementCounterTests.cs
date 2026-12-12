namespace Sy11a.Gate.Variants.Tests;

public sealed class UsingPlacementCounterTests
{
    private static readonly UsingPlacementCounter _counter = new();

    [Theory]
    [InlineData("namespace N { using System; }", "inside-namespace|System")]
    [InlineData("namespace N { using System; using System.Text; }", "inside-namespace|System inside-namespace|System.Text")]
    [InlineData("namespace N;\nusing System;", "inside-namespace|System")]
    [InlineData("namespace N;\nusing System;\nusing System.IO;", "inside-namespace|System inside-namespace|System.IO")]
    public void Counts_UsingsInsideANamespace_AsInside(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("using System;\nnamespace N { }", "outside-namespace|System")]
    [InlineData("using System;\nusing System.IO;\nnamespace N { }", "outside-namespace|System outside-namespace|System.IO")]
    [InlineData("using System;\nnamespace N;", "outside-namespace|System")]
    [InlineData("using System;\nnamespace N { class C { } }", "outside-namespace|System")]
    public void Counts_UsingsAtTheTopOfAFileWithANamespace_AsOutside(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("extern alias A;\nusing System;\nnamespace N { }")]
    [InlineData("using System;\n[assembly: System.CLSCompliant(false)]\nnamespace N { }")]
    [InlineData("using System;\n[module: System.CLSCompliant(false)]\nnamespace N { }")]
    [InlineData("using System;\nclass C { }\nnamespace N { }")]
    [InlineData("using System;\nSystem.Console.WriteLine();\nnamespace N { }")]
    public void YieldsNoSite_WhenAnotherItemSitsBesideTheNamespace(string source)
    {
        Assert.Empty(Probe.Sites(_counter, source));
        Assert.Equal("outside-namespace|System", Probe.Joined(_counter, "using System;\nnamespace N { }"));
    }

    [Fact]
    public void Counts_UsingInAnActiveIfBranch_InsideANamespace_AsInside()
        => Assert.Equal("inside-namespace|System", Probe.Joined(_counter, "namespace N {\n#if !SY11A_UNDEFINED\nusing System;\n#endif\n}"));

    [Fact]
    public void YieldsNoSite_ForAUsingInADisabledIfBranch()
        => Assert.Empty(Probe.Sites(_counter, "namespace N {\n#if SY11A_UNDEFINED\nusing System;\n#endif\n}"));

    [Theory]
    [InlineData("using System;")]
    [InlineData("using System;\nclass C { }")]
    [InlineData("using System;\nusing X = System.Int32;\nclass C { }")]
    public void YieldsNoSite_WhenTheFileHasNoNamespace(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Theory]
    [InlineData("global using System;\nnamespace N { }")]
    [InlineData("global using System;\nnamespace N;")]
    [InlineData("global using System;")]
    [InlineData("global using static System.Math;\nnamespace N { }")]
    [InlineData("global using X = System.Int32;\nnamespace N { }")]
    public void YieldsNoSite_ForGlobalUsings(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Fact]
    public void Counts_GlobalUsing_NextToAPlainUsing_OnlyForThePlainOne()
        => Assert.Equal("outside-namespace|System.IO", Probe.Joined(_counter, "global using System;\nusing System.IO;\nnamespace N { }"));

    [Theory]
    [InlineData("using X = System.Int32;\nnamespace N { }", "outside-namespace|System.Int32")]
    [InlineData("using static System.Math;\nnamespace N { }", "outside-namespace|System.Math")]
    [InlineData("namespace N { using X = System.Int32; }", "inside-namespace|System.Int32")]
    [InlineData("namespace N { using static System.Math; }", "inside-namespace|System.Math")]
    [InlineData("namespace N;\nusing X = System.Int32;", "inside-namespace|System.Int32")]
    [InlineData("namespace N;\nusing static System.Math;", "inside-namespace|System.Math")]
    public void Counts_AliasAndStaticUsings_LikePlainUsings(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("namespace A { using X; namespace B { using Y; } }", "inside-namespace|X inside-namespace|Y")]
    [InlineData("namespace A.B { using X; }", "inside-namespace|X")]
    [InlineData("using X;\nnamespace A { namespace B { } }", "outside-namespace|X")]
    [InlineData("using X;\nnamespace A { using Y; }", "outside-namespace|X inside-namespace|Y")]
    [InlineData("using X;\nnamespace A { using Y; }\nnamespace B { using Z; }", "outside-namespace|X inside-namespace|Y inside-namespace|Z")]
    public void Counts_EachUsing_ByItsOwnParent_InSourceOrder(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Fact]
    public void Counts_FileScopedNamespace_WithAUsingBeforeAndAfter()
        => Assert.Equal("outside-namespace|X inside-namespace|Y", Probe.Joined(_counter, "using X;\nnamespace N;\nusing Y;"));

    [Fact]
    public void YieldsNoSite_ForAUsingStatement()
        => Assert.Empty(Probe.Sites(_counter, "namespace N { class C { void M() { using (var d = (System.IDisposable)null) { } using var e = (System.IDisposable)null; } } }"));

    [Fact]
    public void SiteSpan_IsTheDirectivesName_NotTheKeyword()
    {
        const string source = "using System.Text;\nnamespace N { }";

        Assert.Equal("outside-namespace|System.Text", Probe.Joined(_counter, source));
    }

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("using-placement", _counter.Family);
        Assert.Equal(["IDE0065"], _counter.RuleIds);
        Assert.Equal(["inside-namespace", "outside-namespace"], _counter.Variants);
    }
}
