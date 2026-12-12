using Sy11a.Git.Cli;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The texts the <c>--point</c> option takes (0010 R-011): the four run points, and an unknown text is a failure.
/// </summary>
public sealed class RunPointParserTests
{
    [Theory]
    [InlineData("pre-push", "PrePush")]
    [InlineData("pre-create", "PreCreate")]
    [InlineData("local-ci", "LocalCi")]
    [InlineData("merge", "Merge")]
    public void TryParse_a_known_name_gives_its_point(string text, string expected)
    {
        bool parsed = RunPointParser.TryParse(text, out GatePoint point);

        Assert.True(parsed);
        Assert.Equal(Enum.Parse<GatePoint>(expected), point);
    }

    [Theory]
    [InlineData("")]
    [InlineData("prepush")]
    [InlineData("PRE-PUSH")]
    [InlineData("ci")]
    [InlineData(" merge")]
    public void TryParse_an_unknown_name_fails(string text)
        => Assert.False(RunPointParser.TryParse(text, out _));

    [Fact]
    public void TryParse_null_fails()
        => Assert.False(RunPointParser.TryParse(null, out _));

    [Fact]
    public void TryParse_a_failure_leaves_the_default_point_local_ci()
    {
        _ = RunPointParser.TryParse("nonsense", out GatePoint point);

        Assert.Equal(GatePoint.LocalCi, point);
    }
}
