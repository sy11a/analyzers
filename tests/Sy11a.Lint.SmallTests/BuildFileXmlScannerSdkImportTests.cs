using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The <c>&lt;Import&gt;</c> findings of <see cref="BuildFileXmlScanner.Scan"/>: an SDK import whose Sdk or Project carries an
/// MSBuild expression cannot be evaluated, and an explicit import of the .NET SDK's Sdk.props or Sdk.targets imports the SDK a
/// second time. A plain file import is a normal import.
/// </summary>
public sealed class BuildFileXmlScannerSdkImportTests : IDisposable
{
    private const string CannotEvaluate = "the gate cannot evaluate this expression";

    private const string SecondImport = "an explicit Import of Sdk.targets/Sdk.props imports the SDK a second time and overrides the gate's recorded properties; remove the Import";

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    // The Import findings of a Directory.Build.targets whose second line is `importLine`, with the column of each finding
    // turned back into the attribute name it points at.
    private List<(string Message, int Line, string Attribute)> ImportFindings(string importLine)
    {
        string file = _repo.WriteFile("Directory.Build.targets", "<Project>\n" + importLine + "\n</Project>\n");

        return [.. BuildFileXmlScanner.Scan(file)
            .Where(f => f.Message is CannotEvaluate or SecondImport)
            .Select(f => (f.Message, f.Line, AttributeAt(importLine, f.Column))),];
    }

    private static string AttributeAt(string line, int column)
    {
        string rest = line[(column - 1)..];
        return rest[..rest.IndexOf('=', StringComparison.Ordinal)];
    }

    [Theory]
    [InlineData("Sdk.targets")]
    [InlineData("Sdk.props")]
    [InlineData("SDK.TARGETS")]
    [InlineData("Microsoft.NET.Sdk/Sdk/Sdk.props")]
    public void AnExplicitImportOfTheNetSdk_IsTheSecondImportFindingAtTheSdkAttribute(string project)
    {
        List<(string, int, string)> findings = ImportFindings($"  <Import Project=\"{project}\" Sdk=\"Microsoft.NET.Sdk\" />");

        Assert.Equal([(SecondImport, 2, "Sdk")], findings);
    }

    [Theory]
    [InlineData("Microsoft.NET.Sdk.Web")]
    [InlineData("Microsoft.NET.Sdk/11.0.100")]
    [InlineData("microsoft.net.sdk")]
    public void TheNetSdkFamilyInAnyShape_IsTheSecondImportFinding(string sdk)
    {
        List<(string, int, string)> findings = ImportFindings($"  <Import Sdk=\"{sdk}\" Project=\"Sdk.targets\" />");

        Assert.Equal([(SecondImport, 2, "Sdk")], findings);
    }

    [Theory]
    [InlineData("  <Import Sdk=\"Contoso.Sdk\" Project=\"Sdk.targets\" />")]
    [InlineData("  <Import Sdk=\"Microsoft.NET.Sdk\" />")]
    [InlineData("  <Import Sdk=\"Microsoft.NET.Sdk\" Project=\"Other.targets\" />")]
    [InlineData("  <Import Project=\"Sdk.targets\" />")]
    [InlineData("  <Import Project=\"$(MSBuildThisFileDirectory)Sdk.targets\" />")]
    [InlineData("  <Import Sdk=\"\" Project=\"$(X)\" />")]
    public void AnImportThatIsNotASecondNetSdkImportAndNoSdkExpression_IsNoFinding(string importLine)
        => Assert.Empty(ImportFindings(importLine));

    [Fact]
    public void AnExpressionInTheSdkAttribute_CannotBeEvaluated()
    {
        List<(string, int, string)> findings = ImportFindings("  <Import Sdk=\"$(MySdk)\" Project=\"Sdk.targets\" />");

        Assert.Equal([(CannotEvaluate, 2, "Sdk")], findings);
    }

    [Theory]
    [InlineData("$(Root)Sdk.props")]
    [InlineData("@(Items)")]
    [InlineData("%(Meta)")]
    public void AnExpressionInTheProjectOfAnSdkImport_CannotBeEvaluated(string project)
    {
        List<(string, int, string)> findings = ImportFindings($"  <Import Sdk=\"Contoso.Sdk\" Project=\"{project}\" />");

        Assert.Equal([(CannotEvaluate, 2, "Project")], findings);
    }

    [Fact]
    public void ExpressionsInBothAttributes_AreTwoFindingsInAttributeOrder()
    {
        List<(string, int, string)> findings = ImportFindings("  <Import Sdk=\"$(MySdk)\" Project=\"$(MyProject)\" />");

        Assert.Equal([(CannotEvaluate, 2, "Sdk"), (CannotEvaluate, 2, "Project")], findings);
    }

    [Fact]
    public void AnExpressionInTheProjectOfANetSdkImportOfSdkProps_IsBothFindings()
    {
        List<(string, int, string)> findings = ImportFindings("  <Import Sdk=\"Microsoft.NET.Sdk\" Project=\"$(Dir)Sdk.props\" />");

        Assert.Equal([(CannotEvaluate, 2, "Project"), (SecondImport, 2, "Sdk")], findings);
    }

    [Fact]
    public void TheAttributeNames_AreMatchedIgnoringCase()
    {
        List<(string, int, string)> findings = ImportFindings("  <Import sdk=\"Microsoft.NET.Sdk\" project=\"Sdk.targets\" />");

        Assert.Equal([(SecondImport, 2, "sdk")], findings);
    }
}
