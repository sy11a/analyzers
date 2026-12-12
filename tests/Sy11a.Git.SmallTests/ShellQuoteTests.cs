using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The quoting of a text for a POSIX shell (0010 R-032): a text is a literal, whatever it holds.
/// </summary>
public sealed class ShellQuoteTests
{
    [Fact]
    public void A_single_quote_ends_the_quoted_text_is_escaped_and_the_text_opens_again()
        => Assert.Equal("'it'\\''s'", ShellQuote.Quote("it's"));

    [Theory]
    [InlineData("$(id)")]
    [InlineData("`id`")]
    [InlineData("$HOME")]
    [InlineData("a\\b")]
    [InlineData("say \"hi\"")]
    public void A_text_that_the_shell_would_expand_stays_literal(string text)
        => Assert.Equal("'" + text + "'", ShellQuote.Quote(text));

    [Fact]
    public void An_empty_text_is_an_empty_quoted_text()
        => Assert.Equal("''", ShellQuote.Quote(string.Empty));

    [Fact]
    public void Two_single_quotes_are_two_escapes()
        => Assert.Equal("''\\'''\\'''", ShellQuote.Quote("''"));
}
