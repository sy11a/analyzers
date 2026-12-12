using Sy11a.Gate.Affected;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1372 (fail closed): <see cref="AffectedSelector.IsBuildInputFile"/>, the reading GitChanges uses to keep an untracked file
/// under a tool's own artifacts root in the change set. A full-build reason (the selector's own file names and extensions) or a
/// source or project file is a build input, by its name alone and case-insensitively; plain run output is not.
/// </summary>
public sealed class AffectedSelectorBuildInputTests
{
    [Theory]
    [InlineData("artifacts/sy11a-test/Directory.Build.props")]
    [InlineData("artifacts/sy11a-test/Directory.Build.targets")]
    [InlineData("artifacts/sy11a-test/Directory.Packages.props")]
    [InlineData("artifacts/sy11a-test/global.json")]
    [InlineData("artifacts/sy11a-test/.editorconfig")]
    [InlineData("artifacts/sy11a-test/NuGet.config")]
    [InlineData("artifacts/sy11a-test/x.globalconfig")]
    [InlineData("artifacts/sy11a-test/x.sln")]
    [InlineData("artifacts/sy11a-test/x.slnx")]
    [InlineData("artifacts/sy11a-test/run/X.cs")]
    [InlineData("artifacts/sy11a-test/run/X.csproj")]
    [InlineData("artifacts/sy11a-test/run/X.fsproj")]
    [InlineData("artifacts/sy11a-test/run/X.props")]
    [InlineData("artifacts/sy11a-test/run/X.targets")]
    [InlineData("Directory.Build.props")]
    [InlineData("src/Lib/A.cs")]
    public void IsBuildInputFile_IsTrueForAFullBuildReasonOrASourceOrProjectFile(string path)
        => Assert.True(AffectedSelector.IsBuildInputFile(path));

    // The same names in another case: the selector reads them case-insensitively, and so does the build-input test.
    [Theory]
    [InlineData("artifacts/sy11a-test/directory.build.PROPS")]
    [InlineData("artifacts/sy11a-test/DIRECTORY.BUILD.TARGETS")]
    [InlineData("artifacts/sy11a-test/directory.packages.props")]
    [InlineData("artifacts/sy11a-test/Global.Json")]
    [InlineData("artifacts/sy11a-test/.EditorConfig")]
    [InlineData("artifacts/sy11a-test/nuget.config")]
    [InlineData("artifacts/sy11a-test/NUGET.CONFIG")]
    [InlineData("artifacts/sy11a-test/x.GlobalConfig")]
    [InlineData("artifacts/sy11a-test/x.SLN")]
    [InlineData("artifacts/sy11a-test/x.SlnX")]
    [InlineData("artifacts/sy11a-test/run/X.CS")]
    [InlineData("artifacts/sy11a-test/run/X.CsProj")]
    [InlineData("artifacts/sy11a-test/run/X.PROPS")]
    [InlineData("artifacts/sy11a-test/run/X.Targets")]
    public void IsBuildInputFile_IsCaseInsensitive(string path)
        => Assert.True(AffectedSelector.IsBuildInputFile(path));

    // Plain run output, a .json that is not global.json, and a bare `proj` extension (the `*.*proj` reading needs a name before
    // `proj`) are no build input.
    [Theory]
    [InlineData("artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b.xml")]
    [InlineData("artifacts/sy11a-test/check.sarif")]
    [InlineData("artifacts/sy11a-test/run/Lib.Tests/TestResults/results.trx")]
    [InlineData("artifacts/sy11a-test/mutate.json")]
    [InlineData("artifacts/sy11a-test/global.json.bak")]
    [InlineData("artifacts/sy11a-test/x.proj")]
    [InlineData("artifacts/sy11a-test/proj")]
    [InlineData("artifacts/sy11a-test/run/x.cs.txt")]
    [InlineData("artifacts/sy11a-test/run/")]
    public void IsBuildInputFile_IsFalseForPlainOutput(string path)
        => Assert.False(AffectedSelector.IsBuildInputFile(path));

    [Fact]
    public void IsBuildInputFile_RefusesANullPath()
        => _ = Assert.Throws<ArgumentNullException>(() => AffectedSelector.IsBuildInputFile(null!));
}
