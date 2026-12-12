using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class SandboxBuildHintTests
{
    private const string Hint =
        "sy11a-test: Stryker could not build Lib.SmallTests inside the sandbox, which hides the host's /tmp. "
        + "If the NuGet packages folder lies under /tmp through the repository's nuget.config, "
        + "set NUGET_PACKAGES on the host or move the folder out of /tmp.";

    // Appended after the path under test, so the build-failure check passes without changing the character before `/tmp/`.
    private const string FailureMarker = " No project found";

    // The shape of the 10-19 nightly (#506): a design-time build failure that names a missing source file under the
    // repository, not under /tmp. The sandbox's /tmp is not the cause, so the hint would mislead.
    private const string NonTmpFileNotFound =
        "Stryker.NET failed to mutate your project. For more information see the logs below:\n"
        + "System.IO.FileNotFoundException: Could not find file '/home/admin/repo/src/Sy11a.Lint/MakeTypesInternalSuppressor.cs'.\n"
        + "error: No project found\n"
        + "the simulated build failed for Sy11a.Lint";

    [Theory]
    [InlineData("small", "error: No project found in /tmp/nuget/packages", true)]
    [InlineData("small", "the simulated build failed for x: /tmp/nuget/packages/a.nupkg", true)]
    [InlineData("small", "something else broke in /tmp/x", false)]
    [InlineData("small", "", false)]
    [InlineData("medium", "error: No project found in /tmp/nuget/packages", false)]
    [InlineData("medium", "the simulated build failed for x: /tmp/nuget/packages/a.nupkg", false)]
    public void SandboxBuildHint_AppliesToTheSmallTierAndTheTwoBuildFailuresOnly(string tier, string output, bool expectsHint)
        => Assert.Equal(expectsHint ? Hint : null, MutateCommand.SandboxBuildHint(tier, output, "Lib.SmallTests"));

    [Theory]
    [InlineData("error: No project found")]
    [InlineData("the simulated build failed for x")]
    [InlineData("error: No project found in /home/admin/.cache/nuget/packages")]
    public void SandboxBuildHint_WithoutATmpPathInTheOutput_IsNull(string output)
        => Assert.Null(MutateCommand.SandboxBuildHint("small", output, "Lib.SmallTests"));

    [Fact]
    public void SandboxBuildHint_ForAFileNotFoundOutsideTmp_IsNull()
        => Assert.Null(MutateCommand.SandboxBuildHint("small", NonTmpFileNotFound, "Lib.SmallTests"));

    [Theory]
    [InlineData("/tmp/x")]
    [InlineData("error: No project found in /tmp/x")]
    [InlineData("error:\t/tmp/x")]
    [InlineData("error:\n/tmp/x")]
    [InlineData("error:\r/tmp/x")]
    [InlineData("path '/tmp/x'")]
    [InlineData("path \"/tmp/x\"")]
    [InlineData("path (/tmp/x)")]
    [InlineData("path [/tmp/x]")]
    [InlineData("path=/tmp/x")]
    [InlineData("path:/tmp/x")]
    [InlineData("a,/tmp/x")]
    public void SandboxBuildHint_WithATmpPathAfterAnyCountingCharacter_IsTheHint(string output)
        => Assert.Equal(Hint, MutateCommand.SandboxBuildHint("small", output + FailureMarker, "Lib.SmallTests"));

    [Theory]
    [InlineData("error: No project found in /home/u/.cache/sy11a-ci/tmp/x")]
    [InlineData("error: No project found in /var/tmp/x")]
    [InlineData("error: No project found in a/tmp/x")]
    [InlineData("error: No project found in ./tmp/x")]
    public void SandboxBuildHint_WithATmpSubstringInsideAnotherPath_IsNull(string output)
        => Assert.Null(MutateCommand.SandboxBuildHint("small", output + FailureMarker, "Lib.SmallTests"));

    [Fact]
    public void SandboxBuildHint_WithANonCountingTmpFirstAndACountingOneLater_IsTheHint()
    {
        string? hint = MutateCommand.SandboxBuildHint("small", "error: No project found in /var/tmp/x and in /tmp/y", "Lib.SmallTests");

        Assert.Equal(Hint, hint);
    }
}
