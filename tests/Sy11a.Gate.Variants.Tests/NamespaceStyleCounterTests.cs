using Microsoft.CodeAnalysis.CSharp;

namespace Sy11a.Gate.Variants.Tests;

public sealed class NamespaceStyleCounterTests
{
    private static readonly NamespaceStyleCounter _counter = new();

    [Theory]
    [InlineData("namespace N { }", "block-scoped|N")]
    [InlineData("namespace A.B { class C { } }", "block-scoped|A.B")]
    [InlineData("namespace N;", "file-scoped|N")]
    [InlineData("namespace A.B;\nclass C { }", "file-scoped|A.B")]
    [InlineData("using System;\nnamespace N { class C { } }", "block-scoped|N")]
    public void Counts_EachVariant_AtTheName_InSourceOrder(string source, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, source));

    [Theory]
    [InlineData("namespace A { } namespace B { }")]
    [InlineData("namespace A { namespace B { } }")]
    [InlineData("namespace A { namespace B { namespace C { } } }")]
    [InlineData("namespace A { namespace B { } namespace C { } }")]
    [InlineData("class X { } namespace N { }")]
    [InlineData("namespace N { } class X { }")]
    public void Skips_BlockNamespaces_WhereFileScopedIsNotPossible(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Fact]
    public void Skips_BlockNamespace_BeforeCSharp10()
        => Assert.Empty(Probe.Sites(_counter, "namespace N { class C { } }", LanguageVersion.CSharp9));

    [Fact]
    public void Counts_BlockNamespace_FromCSharp10()
    {
        string joined = Probe.Joined(_counter, "namespace N { class C { } }", LanguageVersion.CSharp10);

        Assert.Equal("block-scoped|N", joined);
    }

    [Fact]
    public void Counts_FileScopedNamespace_RegardlessOfVersion()
        => Assert.Equal("file-scoped|N", Probe.Joined(_counter, "namespace N;", LanguageVersion.CSharp10));

    [Theory]
    [InlineData("")]
    [InlineData("class C { }")]
    public void YieldsNoSite_WhenTheFileHasNoNamespace(string source)
        => Assert.Empty(Probe.Sites(_counter, source));

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("namespace-style", _counter.Family);
        Assert.Equal(["IDE0161"], _counter.RuleIds);
        Assert.Equal(["block-scoped", "file-scoped"], _counter.Variants);
    }
}
