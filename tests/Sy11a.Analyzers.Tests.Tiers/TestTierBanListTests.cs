using System.IO.Compression;
using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// The tier banned-symbol lists (R-022, R-023, R-025, R-026) as RS0030 in a consumer of the packed package. The
/// fixture's <c>Usage/Tiered.cs</c> marks each line with the lowest tier that bans it; the tests compare the lines
/// RS0030 reported with those markers.
/// </summary>
public sealed class TestTierBanListTests(PackageFixture package)
{
    private const string Project = "TierProject";
    private const string Rule = "RS0030";

    private static string Include(params string[] files) =>
        "<ItemGroup>" + string.Concat(files.Select(f => $"<Compile Include=\"Usage/{f}\" />")) + "</ItemGroup>";

    private static string[] Markers(string commaSeparated) => commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static string UsageFile(Consumer consumer, string name) => Path.Combine(consumer.ProjectDirectory, "Usage", name);

    private static void AssertReported(Consumer consumer, CommandResult result, string file, params string[] markers)
    {
        HashSet<int> expected = TierBuilds.MarkedLines(UsageFile(consumer, file), markers);
        HashSet<int> reported = TierBuilds.ReportedLines(result, Rule, file);

        Assert.Equal(expected.Order(), reported.Order());
    }

    // Extends the consumer's project with the extra MSBuild and builds it; the reported lines only count in a build that
    // compiled, so the build is checked for compiler errors before its result is handed back.
    private static async Task<CommandResult> BuildAsync(Consumer consumer, string extra)
    {
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, Project + ".csproj"), extra);

        CommandResult result = await consumer.RunAsync("build");

        TierBuilds.AssertNoCompilerErrors(result);
        return result;
    }

    [Theory]
    [InlineData("small", "banned:small,banned:medium")]
    [InlineData("medium", "banned:medium")]
    [InlineData("large", "")]
    public async Task TestProject_GetsExactlyItsTiersBansAsRs0030Async(string tier, string bannedMarkers)
    {
        using Consumer consumer = package.CreateConsumer(Project);

        CommandResult result = await BuildAsync(consumer, TierBuilds.Props(tier, isTestProject: true) + Include("Tiered.cs"));

        AssertReported(consumer, result, "Tiered.cs", Markers(bannedMarkers));
    }

    [Fact]
    public async Task TierWithTrailingWhitespace_StillGetsTheSmallListsAsync()
    {
        using Consumer consumer = package.CreateConsumer(Project);

        CommandResult result = await BuildAsync(
            consumer,
            TierBuilds.Props(TierBuilds.Padded("small"), isTestProject: true) + TierBuilds.ShowTier + Include("Tiered.cs"));

        Assert.Contains("Tier=[small ]", result.Output, StringComparison.Ordinal);
        AssertReported(consumer, result, "Tiered.cs", "banned:small", "banned:medium");
    }

    [Fact]
    public async Task TierSetInDirectoryBuildTargets_StillGetsTheSmallListsAsync()
    {
        // The package targets are imported before Directory.Build.targets, so the tier must be read when the targets run.
        using Consumer consumer = package.CreateConsumer(Project);
        TierBuilds.WriteBuildTargets(consumer, "<Sy11aTestTier Condition=\"'$(IsTestProject)'=='true'\">small</Sy11aTestTier>");

        CommandResult result = await BuildAsync(consumer, TierBuilds.Props(tier: null, isTestProject: true) + Include("Tiered.cs"));

        AssertReported(consumer, result, "Tiered.cs", "banned:small", "banned:medium");
    }

    [Fact]
    public async Task TestSupport_DeclaringSmall_GetsTheSmallListAndTheTestProjectRulesAsync()
    {
        using Consumer consumer = package.CreateConsumer(Project);

        CommandResult result = await BuildAsync(consumer, TierBuilds.Props("small") + Include("Tiered.cs", "Awaiter.cs"));

        AssertReported(consumer, result, "Tiered.cs", "banned:small", "banned:medium");
        Assert.Equal([8], TierBuilds.ReportedLines(result, "RCS1090", "Awaiter.cs").Order());
    }

    [Theory]
    [InlineData("small", "banned:small,banned:medium")]
    [InlineData("large", "")]
    public async Task RepositoryBannedSymbols_AddOnTopAndNothingInThePackageLoosensAsync(string tier, string packageMarkers)
    {
        using Consumer consumer = package.CreateConsumer(Project);

        CommandResult result = await BuildAsync(
            consumer,
            TierBuilds.Props(tier, isTestProject: true)
            + "<ItemGroup><AdditionalFiles Include=\"BannedSymbols.txt\" /></ItemGroup>"
            + Include("Tiered.cs", "Own.cs"));

        AssertReported(consumer, result, "Own.cs", "banned:own");
        AssertReported(consumer, result, "Tiered.cs", Markers(packageMarkers));
        Assert.Contains("The repository bans Greeter.Hello", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Nupkg_ContainsTheTestGateAnalyzerAndBothTierLists()
    {
        using ZipArchive archive = ZipFile.OpenRead(package.PackagePath);
        List<string> entries = [.. archive.Entries.Select(e => e.FullName)];

        Assert.Contains("analyzers/dotnet/cs/Sy11a.Analyzers.TestGate.dll", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/BannedSymbols.Sy11a.TierSmall.txt", entries, StringComparer.Ordinal);
        Assert.Contains("buildTransitive/BannedSymbols.Sy11a.TierMedium.txt", entries, StringComparer.Ordinal);
    }
}
