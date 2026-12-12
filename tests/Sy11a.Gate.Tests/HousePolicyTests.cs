namespace Sy11a.Gate.Tests;

public sealed class HousePolicyTests
{
    [Fact]
    public void Parse_BlankHashAndSemicolonLines_AreSkipped()
    {
        HousePolicy policy = HousePolicy.Parse("\n   \n# a = 1\n; b = 2\nc = 3\n");

        Assert.False(policy.TryGet("a", out _));
        Assert.False(policy.TryGet("b", out _));
        Assert.True(policy.TryGet("c", out string? value));
        Assert.Equal("3", value);
    }

    [Fact]
    public void Parse_SplitsAtTheFirstEqualsAndTrims()
    {
        HousePolicy policy = HousePolicy.Parse("  key  =  a = b  \n");

        Assert.True(policy.TryGet("key", out string? value));
        Assert.Equal("a = b", value);
    }

    [Fact]
    public void TryGet_KeysAreCaseInsensitive()
    {
        HousePolicy policy = HousePolicy.Parse("Dotnet_Style_X = true\n");

        Assert.True(policy.TryGet("DOTNET_STYLE_x", out string? value));
        Assert.Equal("true", value);
    }

    [Fact]
    public void Parse_TheLastLineForAKeyWins()
    {
        HousePolicy policy = HousePolicy.Parse("k = 1\nK = 2\n");

        Assert.True(policy.TryGet("k", out string? value));
        Assert.Equal("2", value);
    }

    [Fact]
    public void Parse_ALineWithNoEquals_ThrowsNamingItsLineNumber()
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => HousePolicy.Parse("a = 1\n# c\nbroken\n"));

        Assert.Contains("line 3", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_CrlfLineEndings_Work()
    {
        HousePolicy policy = HousePolicy.Parse("a = 1\r\n# c\r\nb = 2\r\n");

        Assert.True(policy.TryGet("a", out string? a));
        Assert.Equal("1", a);
        Assert.True(policy.TryGet("b", out string? b));
        Assert.Equal("2", b);
    }

    [Fact]
    public void Parse_Null_Throws()
        => _ = Assert.Throws<ArgumentNullException>(() => HousePolicy.Parse(null!));

    [Theory]
    [InlineData("csharp_prefer_braces", "true")]
    [InlineData("csharp_style_var_elsewhere", "false")]
    [InlineData("dotnet_diagnostic.IDE0007.severity", "none")]
    public void Embedded_HasTheShippedValue(string key, string expected)
    {
        Assert.True(HousePolicy.Embedded.TryGet(key, out string? value));
        Assert.Equal(expected, value);
    }

    // Parse reads a narrower grammar than Roslyn's editorconfig reader (#560): it has no `key: value` lines, no
    // `[section]` lines, and it keeps a trailing `# ...` or `; ...` as part of the value. The shipped globalconfig is
    // the only input, so this test pins that it stays inside the grammar Parse reads; a line outside it fails here
    // with its line number, instead of throwing in the census or padding its draft.
    [Fact]
    public void Embedded_TheShippedGlobalconfigStaysInsideTheGrammarParseReads()
    {
        string text = File.ReadAllText(Path.Combine(Sy11a.Lint.Tests.RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive", "Sy11a.Analyzers.globalconfig"));
        string[] lines = text.Split('\n');
        int settings = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length is 0 || line[0] is '#' or ';')
            {
                continue;
            }

            Assert.True(IsInsideParsedGrammar(line), "line " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " is outside the grammar HousePolicy.Parse reads: '" + line + "'.");
            settings++;
        }

        Assert.True(settings > 0);
        Assert.True(HousePolicy.Embedded.TryGet("is_global", out string? isGlobal));
        Assert.Equal("true", isGlobal);
    }

    [Theory]
    [InlineData("key: value")]
    [InlineData("[*.cs]")]
    [InlineData("key = value # comment")]
    [InlineData("key = value ; comment")]
    [InlineData("key = ")]
    [InlineData("a b = 1")]
    public void IsInsideParsedGrammar_RefusesTheLinesRoslynReadsAndParseDoesNot(string line)
        => Assert.False(IsInsideParsedGrammar(line));

    [Theory]
    [InlineData("key = value")]
    [InlineData("dotnet_diagnostic.CA1000.severity = none")]
    [InlineData("dotnet_naming_style.x-y.capitalization = pascal_case")]
    public void IsInsideParsedGrammar_AcceptsAKeyEqualsValueLine(string line)
        => Assert.True(IsInsideParsedGrammar(line));

    private static bool IsInsideParsedGrammar(string line)
    {
        int equals = line.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0)
        {
            return false;
        }

        string key = line[..equals].Trim();
        string value = line[(equals + 1)..].Trim();
        return key.Length > 0
            && key.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')
            && value.Length > 0
            && value.IndexOfAny(['#', ';']) < 0;
    }
}
