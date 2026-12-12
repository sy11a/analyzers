using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// IsTest: either flag equals "true", ignoring case. IsProduction: not a test and an empty or whitespace-only tier
// (a test-support project carries a tier).
public sealed class TestProjectKindTests
{
    [Theory]
    [InlineData("true", "", "", true, false)]
    [InlineData("True", "", "", true, false)]
    [InlineData("", "true", "", true, false)]
    [InlineData("", "TRUE", "", true, false)]
    [InlineData("false", "True", "", true, false)]
    [InlineData("", "", "small", false, false)]
    [InlineData("false", "false", "small", false, false)]
    [InlineData("yes", "1", "small", false, false)]
    [InlineData("false", "", "", false, true)]
    [InlineData("false", "", "   ", false, true)]
    [InlineData("false", "", "\t", false, true)]
    public void IsTestAndIsProduction_FollowTheTestFlagsAndTheTier(
        string isTestProject, string isTestingPlatformApplication, string tier, bool isTest, bool isProduction)
    {
        TestProjectFacts fact = new("/w/P/P.csproj", isTestProject, isTestingPlatformApplication, tier, string.Empty, string.Empty, string.Empty, string.Empty);

        Assert.Equal((isTest, isProduction), (TestProjectKind.IsTest(fact), TestProjectKind.IsProduction(fact)));
    }
}
