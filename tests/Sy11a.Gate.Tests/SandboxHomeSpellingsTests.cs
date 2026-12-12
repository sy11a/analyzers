namespace Sy11a.Gate.Tests;

// #1473 (PR #1484 review minor 2): $HOME by its spelling and its real path (SandboxHomeTmpfs.HomeSpellings, AtOrUnderHome),
// and a path by its spelling and its real path (BuildSandboxArguments.SpelledAndReal), the two-spelling reads every "at or
// under $HOME" and closed-mount test of the sandbox asks. This file uses the helpers the minors added, so it does not compile
// on their base (5fa3cf96b).
public sealed class SandboxHomeSpellingsTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private readonly string _root;

    public SandboxHomeSpellingsTests()
    {
        _root = PathHelper.ResolveFinal(_temp.Path) ?? throw new InvalidOperationException("the temp folder does not resolve");
        _ = Directory.CreateDirectory(Path.Combine(_root, "r", "home"));
        _ = Directory.CreateSymbolicLink(Path.Combine(_root, "lnk"), Path.Combine(_root, "r"));
    }

    public void Dispose() => _temp.Dispose();

    private string Real => Path.Combine(_root, "r", "home");

    private string Linked => Path.Combine(_root, "lnk", "home");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/home")]
    public void HomeSpellings_OfNoAbsoluteHome_IsEmpty(string? home)
    {
        Assert.Empty(SandboxHomeTmpfs.HomeSpellings(home));
        Assert.False(SandboxHomeTmpfs.AtOrUnderHome("/x", home));
    }

    [Fact]
    public void HomeSpellings_OfARealHome_IsItsOneSpellingWithoutATrailingSeparator()
        => Assert.Equal([Real], SandboxHomeTmpfs.HomeSpellings(Real + "/"), StringComparer.Ordinal);

    [Fact]
    public void HomeSpellings_OfAHomeSpelledThroughALink_IsTheSpellingThenTheRealPath()
        => Assert.Equal([Linked, Real], SandboxHomeTmpfs.HomeSpellings(Linked), StringComparer.Ordinal);

    // Under the linked home by either spelling; a sibling of the real home is under neither.
    [Theory]
    [InlineData("r/home/t", true)]
    [InlineData("lnk/home/t", true)]
    [InlineData("r/home", true)]
    [InlineData("r/homex", false)]
    [InlineData("r", false)]
    public void AtOrUnderHome_CountsBothSpellingsOfALinkedHome(string relative, bool expected)
        => Assert.Equal(expected, SandboxHomeTmpfs.AtOrUnderHome(Path.Combine(_root, relative), Linked));

    [Fact]
    public void SpelledAndReal_OfAPathThroughALink_IsTheSpellingThenTheRealPath()
        => Assert.Equal([Linked, Real], BuildSandboxArguments.SpelledAndReal(Linked + "/"), StringComparer.Ordinal);

    [Fact]
    public void SpelledAndReal_OfARealPath_IsItsSpellingAlone()
        => Assert.Equal([Real], BuildSandboxArguments.SpelledAndReal(Real), StringComparer.Ordinal);
}
