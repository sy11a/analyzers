namespace Sy11a.Gate.Tests;

/// <summary>
/// <see cref="CliTokens.OptionShapedError"/>: a token that starts with '-' and has more than one character is an unknown option
/// with an error that names it; every other token is a path and has no error (#725). The tokens of the command line tell where a
/// token stood: the bare <c>--</c> is consumed and a token behind it is a value, not an option (#836).
/// </summary>
public sealed class CliTokensTests
{
    private static string Expected(string shown)
        => "unknown option '" + shown + "' (a path that starts with '-' is written ./" + shown + ")";

    [Theory]
    [InlineData("--bogus")]
    [InlineData("-x")]
    public void AnOptionShapedTokenGetsTheErrorThatNamesIt(string token)
        => Assert.Equal(Expected(token), CliTokens.OptionShapedError(token));

    // The bare '--' with no command line beside it: the caller read it as a value, and no list shows where it stood (#725).
    [Fact]
    public void TheEscapeAloneWithNoCommandLineIsStillOptionShaped()
        => Assert.Equal(Expected("--"), CliTokens.OptionShapedError("--"));

    // The bare '--' is consumed by the command line: it is no positional argument of its own (#836).
    [Fact]
    public void TheEscapeItselfIsConsumedAndIsNoArgumentOfItsOwn()
        => Assert.Null(CliTokens.OptionShapedError("--", ["check", "--full", "--"]));

    // A token behind the bare '--' is a value, not an option (#836).
    [Fact]
    public void ATokenBehindTheEscapeIsAValueAndGetsNoError()
        => Assert.Null(CliTokens.OptionShapedError("-x", ["check", "--full", "--", "-x"]));

    [Theory]
    [InlineData("-")]
    [InlineData("./-x")]
    [InlineData("repo")]
    [InlineData("/abs/path")]
    [InlineData("")]
    public void APathTokenHasNoError(string token)
        => Assert.Null(CliTokens.OptionShapedError(token));

    [Fact]
    public void AHostileTokenIsShownCleaned()
    {
        string? error = CliTokens.OptionShapedError("--a\nb");

        Assert.Equal(Expected("--a?b"), error);
    }

    [Fact]
    public void ANullTokenThrows()
    {
        ArgumentNullException thrown = Assert.Throws<ArgumentNullException>(() => CliTokens.OptionShapedError(null!));

        Assert.Equal("token", thrown.ParamName);
    }
}
