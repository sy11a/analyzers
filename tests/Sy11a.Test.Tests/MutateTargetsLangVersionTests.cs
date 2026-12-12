using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #1541: the production project's MSBuild-evaluated `langVersion` fact, looked up by the project's normalized absolute
// path, is what the pair flow carries into the Stryker config's `language-version`.
public sealed class MutateTargetsLangVersionTests
{
    private const string ProdX = "/repo/src/ProdX/ProdX.csproj";
    private const string ProdY = "/repo/src/ProdY/ProdY.csproj";

    private static TestProjectFacts Facts(string projectPath, string langVersion)
        => new(projectPath, "false", "false", string.Empty, string.Empty, "net10.0", langVersion, "net10.0");

    private static Dictionary<string, TestProjectFacts> FactsByPath(params TestProjectFacts[] facts)
        => MutateTargets.BuildFactsByPath(facts);

    [Fact]
    public void ResolveLangVersion_ReturnsTheLangVersionFactOfThatProject()
    {
        Dictionary<string, TestProjectFacts> factsByPath = FactsByPath(Facts(ProdX, "13.0"), Facts(ProdY, "latest"));

        Assert.Equal("13.0", MutateTargets.ResolveLangVersion(ProdX, factsByPath));
        Assert.Equal("latest", MutateTargets.ResolveLangVersion(ProdY, factsByPath));
    }

    // The fact is passed on as the evaluation gave it: the symbolic-versus-explicit decision belongs to StrykerConfig.
    [Theory]
    [InlineData("preview")]
    [InlineData("Latest")]
    [InlineData(" 12.0 ")]
    public void ResolveLangVersion_PassesTheFactOnUnchanged(string langVersion)
    {
        Dictionary<string, TestProjectFacts> factsByPath = FactsByPath(Facts(ProdX, langVersion));

        Assert.Equal(langVersion, MutateTargets.ResolveLangVersion(ProdX, factsByPath));
    }

    [Fact]
    public void ResolveLangVersion_AProjectWithAnEmptyFact_ReturnsTheEmptyString()
    {
        Dictionary<string, TestProjectFacts> factsByPath = FactsByPath(Facts(ProdX, string.Empty));

        Assert.Equal(string.Empty, MutateTargets.ResolveLangVersion(ProdX, factsByPath));
    }

    [Fact]
    public void ResolveLangVersion_AProjectWithoutAFactsEntry_ReturnsTheEmptyString()
    {
        Dictionary<string, TestProjectFacts> factsByPath = FactsByPath(Facts(ProdX, "13.0"));

        Assert.Equal(string.Empty, MutateTargets.ResolveLangVersion(ProdY, factsByPath));
    }

    [Fact]
    public void ResolveLangVersion_NoFactsAtAll_ReturnsTheEmptyString() =>
        Assert.Equal(string.Empty, MutateTargets.ResolveLangVersion(ProdX, FactsByPath()));

    // The map is keyed by the normalized absolute path; the lookup normalizes the asked path the same way, so a spelling
    // with `.` and `..` segments or a doubled separator finds the entry.
    [Theory]
    [InlineData("/repo/src/ProdX/../ProdX/ProdX.csproj")]
    [InlineData("/repo/src/./ProdX/ProdX.csproj")]
    [InlineData("/repo//src/ProdX/ProdX.csproj")]
    public void ResolveLangVersion_AnUnnormalizedSpellingOfTheProjectPath_FindsTheEntry(string spelling)
    {
        Dictionary<string, TestProjectFacts> factsByPath = FactsByPath(Facts(ProdX, "13.0"));

        Assert.Equal("13.0", MutateTargets.ResolveLangVersion(spelling, factsByPath));
    }

    // The fact's own path is normalized when the map is built, so an unnormalized fact path is found by the plain one.
    [Fact]
    public void ResolveLangVersion_AFactWithAnUnnormalizedProjectPath_IsFoundByTheNormalizedPath()
    {
        Dictionary<string, TestProjectFacts> factsByPath = FactsByPath(Facts("/repo/src/ProdX/../ProdX/ProdX.csproj", "12.0"));

        Assert.Equal("12.0", MutateTargets.ResolveLangVersion(ProdX, factsByPath));
    }

    // A project is never answered with another project's version: a directory of the same name is no entry.
    [Fact]
    public void ResolveLangVersion_ADifferentProjectInTheSameDirectory_IsNotTheEntry()
    {
        Dictionary<string, TestProjectFacts> factsByPath = FactsByPath(Facts(ProdX, "13.0"));

        Assert.Equal(string.Empty, MutateTargets.ResolveLangVersion("/repo/src/ProdX/Other.csproj", factsByPath));
    }
}
