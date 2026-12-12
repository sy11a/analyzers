using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class BaseBuildErrorClassifierTests
{
    [Fact]
    public void ACompilerError_HasFileLineCodeAndMessageWithoutTheProjectSuffix()
    {
        IReadOnlyList<BaseBuildError> errors = BaseBuildErrorClassifier.Parse(
            "/t/tests/X/RuleTests.cs(12,9): error CS0103: The name 'Foo' does not exist in the current context [/t/tests/X/X.csproj]\n");

        BaseBuildError error = Assert.Single(errors);
        Assert.Equal("/t/tests/X/RuleTests.cs", error.File);
        Assert.Equal(12, error.Line);
        Assert.Equal("CS0103", error.Code);
        Assert.Equal("The name 'Foo' does not exist in the current context", error.Message);
    }

    [Theory]
    [InlineData("a.cs(3,1): error IDE0055: Fix formatting [/t/x.csproj]", "IDE0055")]
    [InlineData("a.cs(3,1): error SYT0004: A test must not do that [/t/x.csproj]", "SYT0004")]
    [InlineData("a.cs(3,1): error CA1707: Remove underscores [/t/x.csproj]", "CA1707")]
    [InlineData("/t/x.csproj : error NU1101: Unable to find package Foo", "NU1101")]
    [InlineData("MSBUILD : error MSB1009: Project file does not exist.", "MSB1009")]
    public void ErrorsOfAnyPrefix_Count(string line, string code)
    {
        BaseBuildError error = Assert.Single(BaseBuildErrorClassifier.Parse(line));

        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void AnErrorLineWithoutACode_StillCounts()
    {
        BaseBuildError error = Assert.Single(BaseBuildErrorClassifier.Parse("a.cs(1,1): error : something broke"));

        Assert.Equal("ERROR", error.Code);
        Assert.Equal("something broke", error.Message);
    }

    [Theory]
    [InlineData("a.cs(3,1): warning CS8618: Non-nullable field 'x' must contain a non-null value [/t/x.csproj]")]
    [InlineData("    0 Error(s)")]
    [InlineData("Build succeeded.")]
    [InlineData("")]
    public void WarningsAndSummaryLines_AreNotErrors(string line)
        => Assert.Empty(BaseBuildErrorClassifier.Parse(line));

    [Fact]
    public void TheSameErrorPrintedTwice_IsOneError()
    {
        const string Line = "a.cs(3,1): error CS1002: ; expected [/t/x.csproj]\r\n";

        _ = Assert.Single(BaseBuildErrorClassifier.Parse(Line + Line));
    }

    [Fact]
    public void FilesOf_ListsTheDistinctFiles_AndIsNullWhenAnErrorNamesNone()
    {
        IReadOnlyList<BaseBuildError> named = BaseBuildErrorClassifier.Parse("/t/a.cs(1,1): error CS1: x\n/t/a.cs(2,1): error CS2: y\n/t/b.cs(1,1): error CS3: z\n");
        IReadOnlyList<BaseBuildError> unnamed = BaseBuildErrorClassifier.Parse("/t/a.cs(1,1): error CS1: x\nMSBUILD : error MSB1009: nope\n");

        Assert.Equal(["/t/a.cs", "/t/b.cs"], BaseBuildErrorClassifier.FilesOf(named));
        Assert.Null(BaseBuildErrorClassifier.FilesOf(unnamed));
    }

    [Fact]
    public void Describe_NamesTheCodesAndTheFirstThreeErrors()
    {
        IReadOnlyList<BaseBuildError> errors = BaseBuildErrorClassifier.Parse(
            "/t/a.cs(1,1): error CS1: one\n/t/a.cs(2,1): error CS2: two\n/t/a.cs(3,1): error CS1: three\n/t/a.cs(4,1): error CS4: four\n");

        string text = BaseBuildErrorClassifier.Describe(errors);

        Assert.Contains("CS1, CS2, CS4", text, StringComparison.Ordinal);
        Assert.Contains("one", text, StringComparison.Ordinal);
        Assert.Contains("three", text, StringComparison.Ordinal);
        Assert.DoesNotContain("four", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_OfNoErrors_SaysTheBuildFailedWithoutADiagnostic()
        => Assert.Contains("without a diagnostic", BaseBuildErrorClassifier.Describe([]), StringComparison.Ordinal);

    [Fact]
    public void ABuildThatExitedZeroButPrintedAnError_DidNotSucceed()
    {
        BaseBuildResult result = BaseBuildResult.Of(0, "a.cs(1,1): error IDE0055: Fix formatting");

        Assert.False(result.Succeeded);
        _ = Assert.Single(result.Errors);
    }

    [Fact]
    public void ABuildThatExitedNonZeroWithoutAnyErrorLine_DidNotSucceed()
    {
        BaseBuildResult result = BaseBuildResult.Of(1, "Build FAILED.");

        Assert.False(result.Succeeded);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ACleanBuild_Succeeded()
        => Assert.True(BaseBuildResult.Of(0, "a.cs(3,1): warning CS8618: x\nBuild succeeded.").Succeeded);
}
