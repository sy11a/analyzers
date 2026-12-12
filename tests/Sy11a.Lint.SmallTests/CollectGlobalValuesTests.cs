using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// <see cref="ConfigFileScanner.CollectGlobalValues"/>: whether a generated editorconfig is global, which of its lines the SDK's
/// GenerateMSBuildEditorConfig task never writes (1-based), and the wanted <c>build_property.*</c> values of its section-less
/// part.
/// </summary>
public sealed class CollectGlobalValuesTests
{
    private static (bool IsGlobal, List<int> Foreign, Dictionary<string, string> Values) Collect(params string[] lines)
    {
        Dictionary<string, string> values = [with(StringComparer.Ordinal)];
        (bool isGlobal, List<int> foreign) = ConfigFileScanner.CollectGlobalValues(lines, ["build_property.TargetFramework", "build_property.Missing"], values);
        return (isGlobal, foreign, values);
    }

    [Fact]
    public void TheSdksOwnShape_IsGlobalWithNoForeignLineAndTheWantedValue()
    {
        (bool isGlobal, List<int> foreign, Dictionary<string, string> values) = Collect(
            "# generated",
            "; also a comment",
            string.Empty,
            "   ",
            "is_global = true",
            "build_property.TargetFramework = net11.0 ",
            "build_property.Other = x");

        Assert.True(isGlobal);
        Assert.Empty(foreign);
        Assert.Equal("net11.0", Assert.Single(values).Value);
        Assert.Equal("build_property.TargetFramework", Assert.Single(values).Key);
    }

    [Fact]
    public void AWantedKey_IsMatchedIgnoringCaseAndStoredUnderTheWantedSpelling()
    {
        (_, _, Dictionary<string, string> values) = Collect("is_global = true", "BUILD_PROPERTY.TARGETFRAMEWORK = net11.0");

        Assert.Equal("net11.0", values["build_property.TargetFramework"]);
    }

    [Theory]
    [InlineData("is_global = false")]
    [InlineData("is_global = yes")]
    public void AFileThatIsNotGlobal_FillsNoValue(string isGlobalLine)
    {
        (bool isGlobal, List<int> foreign, Dictionary<string, string> values) = Collect(isGlobalLine, "build_property.TargetFramework = net11.0");

        Assert.False(isGlobal);
        Assert.Empty(foreign);
        Assert.Empty(values);
    }

    [Fact]
    public void AFileWithoutAnIsGlobalLine_IsNotGlobal()
    {
        (bool isGlobal, _, Dictionary<string, string> values) = Collect("build_property.TargetFramework = net11.0");

        Assert.False(isGlobal);
        Assert.Empty(values);
    }

    [Fact]
    public void TheLastIsGlobalAssignment_Wins()
    {
        (bool isGlobal, _, _) = Collect("is_global = false", "is_global = true");

        Assert.True(isGlobal);
    }

    [Fact]
    public void AnUnparsableLineAndAnotherKeyOutsideASection_AreForeign()
    {
        (_, List<int> foreign, _) = Collect("is_global = true", "this is not a property", "dotnet_diagnostic.CA1000.severity = none");

        Assert.Equal([2, 3], foreign);
    }

    [Fact]
    public void AGlobOrRelativeSectionHeader_IsForeignAndSoIsEveryKeyUnderIt()
    {
        (_, List<int> foreign, _) = Collect("is_global = true", "[*.cs]", "build_metadata.Compile.Kind = x", "[relative/file.cs]", "build_property.TargetFramework = net11.0");

        Assert.Equal([2, 3, 4, 5], foreign);
    }

    [Fact]
    public void AFullPathSection_AcceptsOnlyItemMetadataKeys()
    {
        string section = "[" + Path.Combine(Path.GetTempPath(), "App", "A.cs") + "]";

        (bool isGlobal, List<int> foreign, Dictionary<string, string> values) = Collect(
            "is_global = true",
            "build_property.TargetFramework = net11.0",
            section,
            "build_metadata.Compile.Kind = x",
            "build_metadata.Compile. = x",
            "build_metadata.Compile = x",
            "build_property.TargetFramework = net9.0",
            "nonsense");

        Assert.True(isGlobal);
        Assert.Equal([5, 6, 7, 8], foreign);
        Assert.Equal("net11.0", values["build_property.TargetFramework"]);
    }
}
