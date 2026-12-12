namespace Sy11a.Gate.Variants.Tests;

public sealed class FieldPrefixCounterTests
{
    private static readonly FieldPrefixCounter _counter = new();

    [Theory]
    [InlineData("int _a;", "underscore|_a")]
    [InlineData("int a;", "none|a")]
    [InlineData("private int _a;", "underscore|_a")]
    [InlineData("private int a;", "none|a")]
    [InlineData("readonly int _a = 1;", "underscore|_a")]
    [InlineData("private readonly int a = 1;", "none|a")]
    [InlineData("int _a, b, _c;", "underscore|_a none|b underscore|_c")]
    [InlineData("int a; int _b;", "none|a underscore|_b")]
    public void Counts_EachPrivateInstanceField_AtTheIdentifier_InSourceOrder(string members, string expected)
        => Assert.Equal(expected, Probe.Joined(_counter, Probe.InClass(members)));

    [Theory]
    [InlineData("const int _a = 1;")]
    [InlineData("const int a = 1;")]
    [InlineData("static int _a;")]
    [InlineData("static int a;")]
    [InlineData("private static int s_a;")]
    [InlineData("static readonly int _a = 1;")]
    [InlineData("private static readonly int a = 1;")]
    [InlineData("static int _a, b;")]
    [InlineData("public int _a;")]
    [InlineData("public int a;")]
    [InlineData("protected int _a;")]
    [InlineData("internal int _a;")]
    [InlineData("protected internal int _a;")]
    [InlineData("private protected int _a;")]
    [InlineData("public static readonly int A = 1;")]
    [InlineData("int P { get; set; }")]
    public void Skips_ConstStaticAndNonPrivateFields(string members)
        => Assert.Empty(Probe.Sites(_counter, Probe.InClass(members)));

    [Fact]
    public void Counts_InstanceFields_NextToSkippedStaticOnes()
    {
        string joined = Probe.Joined(_counter, Probe.InClass("int _a; static int b; int c;"));

        Assert.Equal("underscore|_a none|c", joined);
    }

    [Fact]
    public void Describes_ItsFamily()
    {
        Assert.Equal("field-prefix", _counter.Family);
        Assert.Equal(["IDE1006"], _counter.RuleIds);
        Assert.Equal(["none", "underscore"], _counter.Variants);
    }
}
