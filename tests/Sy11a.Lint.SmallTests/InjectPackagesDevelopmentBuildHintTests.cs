using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Issue #449: a hash mismatch on Sy11a.Analyzers at the running tool's own version gets one extra SY-TRUST problem that
/// says the tool is a development build and points to the released tool or a private NUGET_PACKAGES folder. Nothing
/// else gets it.
/// </summary>
public sealed class InjectPackagesDevelopmentBuildHintTests
{
    private const string ToolVersion = "0.25.0";
    private const string NotThePinnedVersion = "2.0.0";

    private static ToolProblem Trust(string id, string version, string tail) =>
        new("SY-TRUST", $"{id} {version}: analyzers/dotnet/cs/Sy11a.Analyzers.dll: {tail}");

    [Fact]
    public void HashMismatch_OnSy11aAnalyzersAtToolVersion_AddsOneHint()
    {
        PolicyPackage package = new("Sy11a.Analyzers", ToolVersion);
        List<ToolProblem> problems = [Trust(package.Id, package.Version, "hash mismatch")];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 0, ToolVersion);

        Assert.Equal(2, problems.Count);
        ToolProblem hint = problems[1];
        Assert.Equal("SY-TRUST", hint.Id);
        Assert.StartsWith("Sy11a.Analyzers 0.25.0: ", hint.Message, StringComparison.Ordinal);
        Assert.Contains("development build", hint.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet tool install Sy11a.Lint --version 0.25.0", hint.Message, StringComparison.Ordinal);
        Assert.Contains("NUGET_PACKAGES", hint.Message, StringComparison.Ordinal);
        Assert.Contains("docs/reference/profile-mode-development.md", hint.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(" sy11a-lint,", hint.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("packed tool", hint.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HashMismatch_AmongOtherNewProblems_AddsExactlyOneHint()
    {
        PolicyPackage package = new("Sy11a.Analyzers", ToolVersion);
        List<ToolProblem> problems =
        [
            Trust(package.Id, package.Version, "missing on disk"),
            Trust(package.Id, package.Version, "hash mismatch"),
            Trust(package.Id, package.Version, "hash mismatch"),
        ];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 0, ToolVersion);

        Assert.Equal(4, problems.Count);
        _ = Assert.Single(problems, p => p.Message.Contains("development build", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sy11a.analyzers")]
    [InlineData("SY11A.ANALYZERS")]
    public void PackageId_MatchesCaseInsensitively(string id)
    {
        PolicyPackage package = new(id, ToolVersion);
        List<ToolProblem> problems = [Trust(id, ToolVersion, "hash mismatch")];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 0, ToolVersion);

        Assert.Equal(2, problems.Count);
        Assert.Contains("development build", problems[1].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Meziantou.Analyzer")]
    [InlineData("Sy11a.Analyzers.Extra")]
    [InlineData("Analyzers")]
    public void OtherPackageId_AddsNothing(string id)
    {
        PolicyPackage package = new(id, ToolVersion);
        List<ToolProblem> problems = [Trust(id, ToolVersion, "hash mismatch")];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 0, ToolVersion);

        _ = Assert.Single(problems);
    }

    [Theory]
    [InlineData("0.24.0")]
    [InlineData("0.25.0-dev")]
    [InlineData("0.25.1")]
    public void VersionOtherThanToolVersion_AddsNothing(string version)
    {
        PolicyPackage package = new("Sy11a.Analyzers", version);
        List<ToolProblem> problems = [Trust(package.Id, version, "hash mismatch")];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 0, ToolVersion);

        _ = Assert.Single(problems);
    }

    [Theory]
    [InlineData("missing on disk")]
    [InlineData("not in the embedded set")]
    [InlineData("hash mismatch (expected abc)")]
    public void NewProblemThatIsNotAHashMismatch_AddsNothing(string tail)
    {
        PolicyPackage package = new("Sy11a.Analyzers", ToolVersion);
        List<ToolProblem> problems = [Trust(package.Id, package.Version, tail)];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 0, ToolVersion);

        _ = Assert.Single(problems);
    }

    [Fact]
    public void HashMismatch_BeforeProblemsAtStart_DoesNotCount()
    {
        PolicyPackage package = new("Sy11a.Analyzers", ToolVersion);
        List<ToolProblem> problems =
        [
            Trust("Meziantou.Analyzer", NotThePinnedVersion, "hash mismatch"),
            Trust(package.Id, package.Version, "missing on disk"),
        ];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 1, ToolVersion);

        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void NoNewProblems_AddsNothing()
    {
        PolicyPackage package = new("Sy11a.Analyzers", ToolVersion);
        List<ToolProblem> problems = [Trust(package.Id, package.Version, "hash mismatch")];

        InjectPackages.AddDevelopmentBuildHint(package, problems, 1, ToolVersion);

        _ = Assert.Single(problems);
    }
}
