using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// The wiring of the SYA architecture analyzer in the package (0003 R-062): the manifest is found upward, a missing one
/// is SYA0901, a test project gets the metric rules but not the dependency rules, and a forbidden edge between two
/// projects of one solution is reported. The rules themselves are covered by the analyzer's own tests.
/// </summary>
public sealed class ArchitecturePackageTests(PackageFixture package)
{
    [Fact]
    public async Task ManifestAtTheFixtureRoot_IsFoundUpwardFromAProjectInASubdirectoryAsync()
    {
        // The consumer root keeps the allow-everything manifest, one level above the fixture's own: the nearest one wins.
        using Consumer consumer = package.CreateConsumer("ArchitectureUpward");

        CommandResult result = await consumer.RunAsync("build", "src/Shop/Shop.csproj");

        // SYA0001 needs the fixture manifest's rules: it can only come from the file two directories above the project,
        // not from the farther allow-everything one.
        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.Equal(["SYA0001"], ErrorIds(result));
        Assert.All(
            ErrorLines(result),
            line =>
            {
                Assert.Contains("Order.cs", line, StringComparison.Ordinal);
                Assert.Contains("Shop.Web", line, StringComparison.Ordinal);
            });
    }

    [Fact]
    public async Task NoManifestAboveTheProject_FailsWithSya0901OnlyAsync()
    {
        using Consumer consumer = package.CreateConsumer("Clean", architectureManifest: null);

        CommandResult result = await consumer.RunAsync("build");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.Equal(["SYA0901"], ErrorIds(result));
        Assert.Contains(ErrorLines(result), line => line.Contains("no architecture.yaml found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestProject_GetsTheMetricRulesButNotTheDependencyRulesAsync()
    {
        using Consumer consumer = package.CreateConsumer("ArchitectureTestProject", architectureManifest: null);

        CommandResult result = await consumer.RunAsync("build");

        // Order.cs uses Tests.Web against the manifest (SYA0001 in production code); Scores.Score has a cyclomatic
        // complexity of 31, over the threshold of 15.
        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        string[] sya = [.. ErrorIds(result).Where(id => id.StartsWith("SYA", StringComparison.Ordinal))];
        Assert.Contains("SYA0101", sya, StringComparer.Ordinal);
        Assert.DoesNotContain(sya, id => id.StartsWith("SYA00", StringComparison.Ordinal));
        Assert.DoesNotContain("SYA0901", sya, StringComparer.Ordinal);
        Assert.Contains(
            ErrorLines(result),
            line => line.Contains(": error SYA0101:", StringComparison.Ordinal) && line.Contains("Scores.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TwoProjectSolution_WithAForbiddenEdgeBetweenTheProjects_FailsWithSya0001Async()
    {
        using Consumer consumer = package.CreateConsumer("ArchitectureTwoProjects", architectureManifest: null);

        CommandResult result = await consumer.RunAsync("build", "Two.slnx");

        Assert.True(result.ExitCode is not 0, "build unexpectedly succeeded:" + Environment.NewLine + result.Describe());
        Assert.Equal(["SYA0001"], ErrorIds(result));
        Assert.All(
            ErrorLines(result),
            line =>
            {
                Assert.Contains("Welcome.cs", line, StringComparison.Ordinal);
                Assert.Contains("Alpha.Greeter", line, StringComparison.Ordinal);
            });
    }

    private static string[] ErrorLines(CommandResult result) =>
        [.. result.Output.Split('\n').Where(l => l.Contains(": error ", StringComparison.Ordinal))];

    private static string[] ErrorIds(CommandResult result) =>
        [.. ErrorLines(result).Select(line => PackageTests.ErrorId(line)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
