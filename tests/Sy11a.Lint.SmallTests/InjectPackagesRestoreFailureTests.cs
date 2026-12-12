using System.Reflection;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The line InjectPackages picks out of a failed `dotnet restore` output: the first line that says "error" or starts with a
/// NuGet code, else the last non-empty line, cut to 200 characters.
/// </summary>
public sealed class InjectPackagesRestoreFailureTests
{
    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static string Format(string text)
    {
        MethodInfo method = typeof(InjectPackages).GetMethod("FormatRestoreFailure", NonPublicStatic)!;
        Assert.NotNull(method);
        return (string)method.Invoke(null, [text])!;
    }

    [Theory]
    [InlineData("error CS0001: boom")]
    [InlineData("Build ERROR in project")]
    [InlineData("Restore Failed with Error 5")]
    public void Format_LineWithErrorInAnyCase_IsPickedOverEarlierLines(string errorLine)
    {
        string text = "Determining projects to restore...\n" + errorLine + "\nlast line";

        Assert.Equal(errorLine, Format(text));
    }

    [Theory]
    [InlineData("NU1101: Unable to find package X")]
    [InlineData("NU1012")]
    [InlineData("nu1301 something")]
    [InlineData("NU12 x")]
    public void Format_LineStartingWithNuGetCode_IsPicked(string codeLine)
    {
        string text = "Determining projects to restore...\n" + codeLine + "\nlast line";

        Assert.Equal(codeLine, Format(text));
    }

    [Theory]
    [InlineData("nu")]
    [InlineData("nu1")]
    [InlineData("nuget.org is unreachable")]
    [InlineData("nu12a something")]
    [InlineData("nu12.3 x")]
    public void Format_LineThatIsNotANuGetCode_FallsBackToLastLine(string notCode)
    {
        string text = notCode + "\ndistinct last line";

        Assert.Equal("distinct last line", Format(text));
    }

    [Fact]
    public void Format_TrimsWhitespaceAndSkipsBlankLines()
    {
        const string text = "  \n\t\r\n   NU1101: padded   \t\nlast line";

        Assert.Equal("NU1101: padded", Format(text));
    }

    [Fact]
    public void Format_NoMatch_ReturnsLastNonEmptyLineTrimmed()
    {
        const string text = "first\r\n  second  \r\n   \r\n\r\n";

        Assert.Equal("second", Format(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \r\n\t\n  ")]
    public void Format_EmptyOrWhitespaceText_ReturnsNoOutputMarker(string text) =>
        Assert.Equal("(no restore output)", Format(text));

    [Fact]
    public void Format_MatchingLineLongerThan200_IsCutToExactly200()
    {
        string longLine = "error " + new string('x', 300);

        string result = Format("before\n" + longLine);

        Assert.Equal(200, result.Length);
        Assert.Equal(longLine[..200], result);
    }

    [Fact]
    public void Format_FallbackLineLongerThan200_IsCutToExactly200()
    {
        string longLine = new('a', 250);

        string result = Format("first\n" + longLine);

        Assert.Equal(200, result.Length);
        Assert.Equal(longLine[..200], result);
    }

    [Fact]
    public void Format_LineOfExactly200_IsNotCut()
    {
        string line = new('b', 200);

        Assert.Equal(line, Format(line));
    }
}
