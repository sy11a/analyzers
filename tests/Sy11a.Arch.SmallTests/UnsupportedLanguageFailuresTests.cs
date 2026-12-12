using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// #1317: <see cref="SolutionLoader.UnsupportedLanguageFailures"/> turns every project of the loaded solution that is not C#
/// into a load Failure with the wording the Roslyn 5.0 workspace used, so a solution the gate only partly loaded fails closed.
/// </summary>
public sealed class UnsupportedLanguageFailuresTests
{
    [Fact]
    public void CSharpProjects_AreNoFailure()
        => Assert.Empty(SolutionLoader.UnsupportedLanguageFailures([("C#", "/repo/App/App.csproj", "App"), ("C#", null, "Lib")]));

    [Fact]
    public void NoProject_IsNoFailure()
        => Assert.Empty(SolutionLoader.UnsupportedLanguageFailures([]));

    [Theory]
    [InlineData("Visual Basic", "/repo/Legacy/Legacy.vbproj")]
    [InlineData("F#", "/repo/Fun/Fun.fsproj")]
    [InlineData("c#", "/repo/Odd/Odd.csproj")]
    public void ANonCSharpProject_IsAFailureNamingItsFileAndLanguage(string language, string filePath)
    {
        LoadDiagnostic failure = Assert.Single(SolutionLoader.UnsupportedLanguageFailures([(language, filePath, "Name")]));

        Assert.Equal(
            new LoadDiagnostic(LoadDiagnosticKind.Failure, $"Cannot open project '{filePath}' because the language '{language}' is not supported"),
            failure);
    }

    [Fact]
    public void AProjectWithoutAFilePath_IsNamedByItsProjectName()
    {
        LoadDiagnostic failure = Assert.Single(SolutionLoader.UnsupportedLanguageFailures([("Visual Basic", null, "Legacy")]));

        Assert.Equal("Cannot open project 'Legacy' because the language 'Visual Basic' is not supported", failure.Message);
    }

    [Fact]
    public void AMixedSolution_IsOneFailurePerNonCSharpProjectInProjectOrder()
    {
        LoadDiagnostic[] failures =
        [
            .. SolutionLoader.UnsupportedLanguageFailures(
            [
                ("F#", "/repo/B/B.fsproj", "B"),
                ("C#", "/repo/App/App.csproj", "App"),
                ("Visual Basic", "/repo/A/A.vbproj", "A"),
            ]),
        ];

        Assert.Equal(
            ["Cannot open project '/repo/B/B.fsproj' because the language 'F#' is not supported", "Cannot open project '/repo/A/A.vbproj' because the language 'Visual Basic' is not supported"],
            failures.Select(f => f.Message),
            StringComparer.Ordinal);
        Assert.All(failures, f => Assert.Equal(LoadDiagnosticKind.Failure, f.Kind));
    }
}
