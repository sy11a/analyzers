using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// <see cref="BuildEvidencePaths.Normalize(string, string?)"/>: on Unix a backslash is an ordinary name character, so it is
/// kept and never folded into '/' (#841); the trust checks refuse such a spelling instead.
/// </summary>
public sealed class BuildEvidencePathsTests : IDisposable
{
    private readonly LinkedTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Theory]
    [InlineData("/work/App/a\\b.cs")]
    [InlineData("/work/App/sub\\dir/x.cs")]
    [InlineData("/work/\\App/x.cs")]
    public void OnUnix_ARootedValueKeepsItsBackslash(string value)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.Equal(value, BuildEvidencePaths.Normalize(value));
        Assert.Equal(value, BuildEvidencePaths.Normalize(value, "/work/App"));
    }

    [Theory]
    [InlineData("a\\b.cs", "/work/App/a\\b.cs")]
    [InlineData("sub\\dir/x.cs", "/work/App/sub\\dir/x.cs")]
    [InlineData("\\x.cs", "/work/App/\\x.cs")]
    public void OnUnix_ARelativeValueIsJoinedToTheProjectDirectoryKeepingItsBackslash(string value, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.Equal(expected, BuildEvidencePaths.Normalize(value, "/work/App"));
    }

    [Fact]
    public void OnUnix_ABackslashInTheProjectDirectoryIsKept()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.Equal("/work/A\\pp/x.cs", BuildEvidencePaths.Normalize("x.cs", "/work/A\\pp"));
    }

    [Theory]
    [InlineData("/work/App/x.cs", null, "/work/App/x.cs")]
    [InlineData("x.cs", "/work/App", "/work/App/x.cs")]
    [InlineData("sub/x.cs", "/work/App/", "/work/App/sub/x.cs")]
    [InlineData("/sub/x.cs", "/work/App", "/sub/x.cs")]
    [InlineData("a/../x.cs", "/work/App", "/work/App/x.cs")]
    public void OnUnix_ASlashOnlyValueIsUnchanged(string value, string? directory, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");

        Assert.Equal(expected, BuildEvidencePaths.Normalize(value, directory));
    }

    // #867: the keeping form joins like Normalize but never collapses `.`/`..`, so the trust checks see the spelling.
    [Theory]
    [InlineData("/work/App/../Shared/x.cs", null)]
    [InlineData("/work/App/../Shared/x.cs", "/other")]
    [InlineData("/work/./App/x.cs", "/work/App")]
    [InlineData("/work/App/sub/../", "/work/App")]
    public void OnUnix_NormalizeKeepingSegments_ARootedValueIsReturnedUnchanged(string value, string? directory)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");

        Assert.Equal(value, BuildEvidencePaths.NormalizeKeepingSegments(value, directory));
    }

    [Theory]
    [InlineData("../Shared/x.cs", "/work/App", "/work/App/../Shared/x.cs")]
    [InlineData("./x.cs", "/work/App/", "/work/App/./x.cs")]
    [InlineData("a/../x.cs", "/work/App", "/work/App/a/../x.cs")]
    [InlineData("sub/x.cs", "/work/App", "/work/App/sub/x.cs")]
    [InlineData("x.cs", "/work/A..pp", "/work/A..pp/x.cs")]
    public void OnUnix_NormalizeKeepingSegments_ARelativeValueIsJoinedToTheProjectDirectoryWithoutCollapsing(string value, string directory, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");

        Assert.Equal(expected, BuildEvidencePaths.NormalizeKeepingSegments(value, directory));
    }

    [Fact]
    public void OnUnix_NormalizeKeepingSegments_ARelativeValueWithoutAProjectDirectoryStaysRelative()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");

        Assert.Equal("../x.cs", BuildEvidencePaths.NormalizeKeepingSegments("../x.cs", projectDirectory: null));
        Assert.Equal("../x.cs", BuildEvidencePaths.NormalizeKeepingSegments("../x.cs", string.Empty));
    }

    [Theory]
    [InlineData("a\\..\\b.cs", "/work/App/a\\..\\b.cs")]
    [InlineData("/work/\\App/../x.cs", "/work/\\App/../x.cs")]
    public void OnUnix_NormalizeKeepingSegments_KeepsABackslashAndFoldsNothing(string value, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.Equal(expected, BuildEvidencePaths.NormalizeKeepingSegments(value, "/work/App"));
    }

    [Theory]
    [InlineData("../Shared/x.cs", "/work/Shared/x.cs")]
    [InlineData("a/./../x.cs", "/work/App/x.cs")]
    public void OnUnix_NormalizeStillCollapsesWhereTheKeepingFormDoesNot(string value, string collapsed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");

        Assert.Equal(collapsed, BuildEvidencePaths.Normalize(value, "/work/App"));
        Assert.NotEqual(collapsed, BuildEvidencePaths.NormalizeKeepingSegments(value, "/work/App"), StringComparer.Ordinal);
    }

    [Fact]
    public void OnWindows_NormalizeKeepingSegments_ARootedValueIsReturnedUnchanged_AndARelativeOneIsJoinedWithASlash()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the expected values are Windows paths");

        Assert.Equal(@"C:\work\App\..\x.cs", BuildEvidencePaths.NormalizeKeepingSegments(@"C:\work\App\..\x.cs", @"C:\other"));
        Assert.Equal(@"C:\work\App/..\x.cs", BuildEvidencePaths.NormalizeKeepingSegments(@"..\x.cs", @"C:\work\App\"));
    }

    [Fact]
    public void NormalizeKeepingSegments_AnEmptyValueIsEmpty() =>
        Assert.Equal(string.Empty, BuildEvidencePaths.NormalizeKeepingSegments(string.Empty, "/work/App"));

    // #867: NormalizeTrustPath collapses a `.`/`..` only when every prefix before such a segment resolves to its own lexical path.
    // The .NET SDK itself spells NetAnalyzers as `<sdk>/Sdks/Microsoft.NET.Sdk/targets/../analyzers/...`.
    [Fact]
    public void OnUnix_NormalizeTrustPath_TheSdksOwnDotDotSpellingWithoutLinks_Collapses()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("sdk/Sdks/Microsoft.NET.Sdk/targets");
        string spelled = _tree.At("sdk/Sdks/Microsoft.NET.Sdk/targets/../analyzers/Microsoft.CodeAnalysis.NetAnalyzers.dll");

        Assert.Equal(_tree.At("sdk/Sdks/Microsoft.NET.Sdk/analyzers/Microsoft.CodeAnalysis.NetAnalyzers.dll"), TrustPathProbe.Of(spelled, projectDirectory: null));
    }

    [Fact]
    public void OnUnix_NormalizeTrustPath_APackagesMsBuildThisFileDirectoryDotDotIdiomWithoutLinks_Collapses()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string folder = _tree.Dir("pkg/buildTransitive");

        Assert.Equal(_tree.At("pkg/analyzers/X.dll"), TrustPathProbe.Of("../analyzers/X.dll", folder));
        Assert.Equal(_tree.At("pkg/analyzers/X.dll"), TrustPathProbe.Of(folder + "/../analyzers/X.dll", "/elsewhere"));
    }

    [Fact]
    public void OnUnix_NormalizeTrustPath_ADotSegmentWithoutLinks_Collapses()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("real");

        Assert.Equal(_tree.At("real/x.dll"), TrustPathProbe.Of(_tree.At("real/./x.dll"), projectDirectory: null));
    }

    // Every prefix that is not an existing directory resolving to its own path keeps the raw spelling: a link before a `..` or a
    // `.`, a link only before the second `..`, a missing directory, an unresolvable (cyclic) one.
    [Theory]
    [InlineData("link/../x.dll")]
    [InlineData("link/./x.dll")]
    [InlineData("a/../b/link/../x.dll")]
    [InlineData("missing/deeper/../../x.dll")]
    [InlineData("loop/a/../x.dll")]
    public void OnUnix_NormalizeTrustPath_APrefixThatIsNotItsOwnResolvedDirectory_KeepsTheRawSpelling(string relative)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("a");
        _ = _tree.Dir("b");
        _tree.LinksToRealSub("link", "b/link");
        _ = _tree.Cycle("loop");
        string spelled = _tree.At(relative);

        Assert.False(Directory.Exists(_tree.At("missing")));
        Assert.Equal(spelled, TrustPathProbe.Of(spelled, projectDirectory: null));
    }

    [Fact]
    public void OnUnix_NormalizeTrustPath_ALinkAfterTheLastDotDot_StillCollapses()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("real/sub");
        _ = _tree.Link("real/tail", _tree.At("real/sub"));

        Assert.Equal(_tree.At("real/tail/x.dll"), TrustPathProbe.Of(_tree.At("real/sub/../tail/x.dll"), projectDirectory: null));
    }

    [Fact]
    public void OnUnix_NormalizeTrustPath_ARelativeValueThroughALink_IsJoinedAndKeptRaw()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("real/sub");
        string project = _tree.Dir("App");
        _ = _tree.Link("App/link", _tree.At("real/sub"));

        Assert.Equal(project + "/link/../x.dll", TrustPathProbe.Of("link/../x.dll", project));
    }

    [Fact]
    public void OnUnix_NormalizeTrustPath_APathWithoutDotSegmentsIsUnchangedEvenThroughALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = _tree.Dir("real/sub");
        _ = _tree.Link("link", _tree.At("real/sub"));
        string spelled = _tree.At("link/x.dll");

        Assert.Equal(spelled, TrustPathProbe.Of(spelled, projectDirectory: null));
        Assert.Equal(BuildEvidencePaths.Normalize(spelled), TrustPathProbe.Of(spelled, projectDirectory: null));
    }

    [Fact]
    public void NormalizeTrustPath_AnEmptyValueIsEmpty() =>
        Assert.Equal(string.Empty, TrustPathProbe.Of(string.Empty, "/work/App"));

    // #841: the SDK's own Linux defaults hold backslashes ("obj\\", "obj\\Debug/net10.0/"); MSBuild folds them on use, so these names are folded.
    [Theory]
    [InlineData("BaseIntermediateOutputPath")]
    [InlineData("BaseOutputPath")]
    [InlineData("IntermediateOutputPath")]
    [InlineData("OutDir")]
    [InlineData("GeneratedMSBuildEditorConfigFile")]
    [InlineData("Sy11aGeneratedCodeConfigFile")]
    public void OnUnix_NormalizeEvaluatedProperty_FoldsBackslashesForTheAllowListedNames(string propertyName)
    {
        AssertEvaluated(propertyName, "obj\\Debug/net10.0/", "/work/App/obj/Debug/net10.0/");
        AssertEvaluated(propertyName, "bin\\", "/work/App/bin/");
    }

    // #841: every other name, and every trust property, is kept raw so the trust checks refuse the spelling.
    [Theory]
    [InlineData("Sy11aAnalyzersPackageDir")]
    [InlineData("NuGetPackageRoot")]
    [InlineData("NetCoreRoot")]
    [InlineData("MSBuildBinPath")]
    [InlineData("Foo")]
    public void OnUnix_NormalizeEvaluatedProperty_KeepsTheBackslashForEveryOtherName(string propertyName)
    {
        AssertEvaluated(propertyName, "obj\\Debug/net10.0/", "/work/App/obj\\Debug/net10.0/");
        AssertEvaluated(propertyName, "/opt/do\\tnet/", "/opt/do\\tnet/");
    }

    private static void AssertEvaluated(string propertyName, string value, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        Assert.Equal(expected, BuildEvidencePaths.NormalizeEvaluatedProperty(propertyName, value, "/work/App"));
    }

    [Fact]
    public void AnEmptyValueIsEmpty() => Assert.Equal(string.Empty, BuildEvidencePaths.Normalize(string.Empty, "/work/App"));
}
