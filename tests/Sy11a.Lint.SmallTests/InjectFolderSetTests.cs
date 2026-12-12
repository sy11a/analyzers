using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The inject's pure folder rules (0006 R-023): which analyzer DLLs of a package are C# analyzers, which Roslyn version a
/// versioned folder names, and the condition text under which the unversioned set is the one selected.
/// </summary>
public sealed class InjectFolderSetTests
{
    public static TheoryData<string, string> Classified()
    {
        return new TheoryData<string, string>
        {
            { "analyzers/dotnet/X.dll", "UnversionedDotnetCs" },
            { "analyzers/dotnet/cs/X.dll", "UnversionedDotnetCs" },
            { "analyzers/cs/X.dll", "UnversionedLegacyCs" },
            { "analyzers/dotnet/roslyn4.8/cs/X.dll", "RoslynVersioned" },
            { "analyzers/dotnet/roslyn4.14/cs/X.dll", "RoslynVersioned" },
            { "analyzers/dotnet/roslyn4.8.1/cs/X.dll", "RoslynVersioned" },
            { "ANALYZERS/DOTNET/CS/X.DLL", "UnversionedDotnetCs" },
            { "Analyzers/Cs/X.Dll", "UnversionedLegacyCs" },
            { "Analyzers/Dotnet/Roslyn4.8/CS/X.dll", "RoslynVersioned" },
            { "analyzers/dotnet/vb/X.dll", "NotCSharp" },
            { "analyzers/vb/X.dll", "NotCSharp" },
            { "analyzers/dotnet/fsharp/X.dll", "NotCSharp" },
            { "analyzers/fsharp/X.dll", "NotCSharp" },
            { "analyzers/dotnet/roslyn4.8/vb/X.dll", "NotCSharp" },
            { "analyzers/dotnet/cs/X.resources.dll", "NotCSharp" },
            { "analyzers/dotnet/cs/de/X.resources.dll", "NotCSharp" },
            { "analyzers/dotnet/roslyn4.8/cs/de/X.resources.dll", "NotCSharp" },
            { "analyzers/cs/X.RESOURCES.DLL", "NotCSharp" },
            { "analyzers/dotnet/roslyn4.8/X.dll", "NotCSharp" },
            { "analyzers/dotnet/roslyn4./cs/X.dll", "NotCSharp" },
            { "analyzers/dotnet/roslyn/cs/X.dll", "NotCSharp" },
            { "analyzers/dotnet/roslyn4/cs/X.dll", "NotCSharp" },
            { "analyzers/dotnet/roslynx.y/cs/X.dll", "NotCSharp" },
            { "analyzers/dotnet/notroslyn4.8/cs/X.dll", "NotCSharp" },
            { "analyzers/dotnet/cs/X.txt", "NotCSharp" },
            { "analyzers/dotnet/cs/X.dll.config", "NotCSharp" },
            { "analyzers/dotnet/cs/X", "NotCSharp" },
            { "lib/net8.0/X.dll", "NotCSharp" },
            { "tools/analyzers/dotnet/cs/X.dll", "NotCSharp" },
            { "buildTransitive/X.dll", "NotCSharp" },
            { "X.dll", "NotCSharp" },
            { "analyzers/X.dll", "NotCSharp" },
            { string.Empty, "NotCSharp" },
        };
    }

    [Theory]
    [MemberData(nameof(Classified))]
    public void ClassifyFolderSet_FollowsTheNuGetAnalyzerFolderRules(string packageRelativeDll, string expected) =>
        Assert.Equal(expected, InjectFileWriter.ClassifyFolderSet(packageRelativeDll).ToString());

    public static TheoryData<string, string> Versions()
    {
        return new TheoryData<string, string>
        {
            { "analyzers/dotnet/roslyn4.8/cs/X.dll", "4.8" },
            { "analyzers/dotnet/roslyn4.14/cs/X.dll", "4.14" },
            { "analyzers/dotnet/roslyn4.8.1/cs/X.dll", "4.8.1" },
            { "ANALYZERS/DOTNET/ROSLYN4.8/CS/X.dll", "4.8" },
            { string.Empty, string.Empty },
            { "analyzers/dotnet/cs/X.dll", string.Empty },
            { "analyzers/cs/X.dll", string.Empty },
            { "analyzers/dotnet/roslyn4./cs/X.dll", string.Empty },
            { "analyzers/dotnet/roslyn/cs/X.dll", string.Empty },
            { "analyzers/dotnet/roslyn4/cs/X.dll", string.Empty },
            { "analyzers/dotnet/roslynx.y/cs/X.dll", string.Empty },
            { "analyzers/dotnet/notroslyn4.8/cs/X.dll", string.Empty },
            { "lib/dotnet/roslyn4.8/cs/X.dll", string.Empty },
            { "analyzers/cs/roslyn4.8/cs/X.dll", string.Empty },
        };
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void ParseRoslynVersion_ReturnsTheVersionOfAVersionedFolderAndNothingElse(string packageRelativeDll, string expected) =>
        Assert.Equal(expected, InjectFileWriter.ParseRoslynVersion(packageRelativeDll));

    [Fact]
    public void UnversionedCondition_IsJustTheCSharpCheck_WhenThePackageHasNoVersionedFolder() =>
        Assert.Equal("'$(Language)' == 'C#'", InjectFileWriter.BuildUnversionedCondition([]));

    [Fact]
    public void UnversionedCondition_IsSelectedOnAnEmptyApiOrAnApiBelowTheLowestVersion_WhenThePackageHasVersionedFolders()
    {
        string condition = InjectFileWriter.BuildUnversionedCondition([new Version(4, 14), new Version(4, 8)]);

        Assert.Equal(
            "'$(Language)' == 'C#' And ('$(_Sy11aInjectApi)' == '' Or !$([MSBuild]::VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '4.8')))",
            condition);
    }

    [Fact]
    public void UnversionedCondition_NamesOnlyTheLowestVersion()
    {
        string condition = InjectFileWriter.BuildUnversionedCondition([new Version(5, 0), new Version(4, 14), new Version(3, 11)]);

        Assert.EndsWith("VersionGreaterThanOrEquals('$(_Sy11aInjectApi)', '3.11')))", condition, StringComparison.Ordinal);
        Assert.DoesNotContain("'4.14'", condition, StringComparison.Ordinal);
        Assert.DoesNotContain("'5.0'", condition, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a;b", "a%3Bb")]
    [InlineData("a$b", "a%24b")]
    [InlineData("a@b", "a%40b")]
    [InlineData("a%b", "a%25b")]
    [InlineData("a'b", "a%27b")]
    [InlineData("a*b", "a%2Ab")]
    [InlineData("a?b", "a%3Fb")]
    [InlineData("%24", "%2524")]
    public void EscapeForMsBuild_EscapesTheCharactersMsBuildReadsSpecially(string value, string expected) =>
        Assert.Equal(expected, InjectFileWriter.EscapeForMsBuild(value));

    [Theory]
    [InlineData("a&b", "a&amp;b")]
    [InlineData("a<b>c", "a&lt;b&gt;c")]
    [InlineData("a\"b", "a&quot;b")]
    [InlineData("a'b", "a%27b")]
    [InlineData("a;b&c", "a%3Bb&amp;c")]
    public void EscapeForXml_EscapesForMsBuildFirstAndThenForXml(string value, string expected) =>
        Assert.Equal(expected, InjectFileWriter.EscapeForXml(value));
}
