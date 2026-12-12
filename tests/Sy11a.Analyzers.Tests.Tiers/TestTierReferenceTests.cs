using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// SYT0002: a test project or test support must not reference test support of a higher tier, read from the
/// referenced assembly's own stamp (R-027, R-028). The fixture has a <c>Support</c> library and a <c>Tests</c> project.
/// </summary>
public sealed class TestTierReferenceTests(PackageFixture package)
{
    private const string MetadataAttribute = "System.Reflection.AssemblyMetadataAttribute";

    private static string TierAttribute(string value) =>
        $"<ItemGroup><AssemblyAttribute Include=\"{MetadataAttribute}\"><_Parameter1>Sy11aTestTier</_Parameter1><_Parameter2>{value}</_Parameter2></AssemblyAttribute></ItemGroup>";

    private async Task<CommandResult> BuildAsync(string supportExtra, string testsExtra, bool xunit3 = false)
    {
        using Consumer consumer = package.CreateConsumer("TierReference");
        if (xunit3)
        {
            // The clean cases run on the canonical shape, so SYT0003 to SYT0006 stay quiet next to SYT0002.
            TierBuilds.UseCentralPackages(consumer);
            TierBuilds.AddXunit3Test(Path.Combine(consumer.ProjectDirectory, "Tests"), "Tests");
            testsExtra += TierBuilds.Xunit3;
        }

        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Support", "Support.csproj"), supportExtra);
        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, "Tests", "Tests.csproj"), testsExtra);

        return await consumer.RunAsync("build", "Tests/Tests.csproj");
    }

    private static void AssertSyt0002NamesSupport(CommandResult result)
    {
        TierBuilds.AssertFailedWith(result, "SYT0002");
        string line = Assert.Single(
            result.Output.Split('\n').Where(l => l.Contains(": error SYT0002:", StringComparison.Ordinal)).Select(l => l.Trim()).Distinct(StringComparer.Ordinal));
        Assert.Contains("references 'Support'", line, StringComparison.Ordinal);
        Assert.Contains("Project 'Tests'", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("large", "small")]
    [InlineData("large", "medium")]
    [InlineData("medium", "small")]
    public async Task ReferencingTestSupportOfAHigherTier_FailsWithSyt0002NamingTheSupportAssemblyAsync(string supportTier, string testsTier)
    {
        CommandResult result = await BuildAsync(TierBuilds.Props(supportTier), TierBuilds.Props(testsTier));

        AssertSyt0002NamesSupport(result);
        Assert.Contains($"Sy11aTestTier '{supportTier}' is a higher tier", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("medium", "medium")]
    [InlineData("small", "medium")]
    public async Task ReferencingTestSupportOfAnEqualOrLowerTier_BuildsCleanAsync(string supportTier, string testsTier)
    {
        CommandResult result = await BuildAsync(TierBuilds.Props(supportTier), TierBuilds.Props(testsTier), xunit3: true);

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.DoesNotContain("SYT000", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestSupportReferencingTestSupportOfAHigherTier_FailsWithSyt0002Async()
    {
        // `Tests` is turned into test support (no test-project flag) that declares `small`.
        CommandResult result = await BuildAsync(
            TierBuilds.Props("large"),
            TierBuilds.Props("small", more: "<IsTestProject>false</IsTestProject>"));

        AssertSyt0002NamesSupport(result);
        Assert.Contains("Sy11aTestTier 'large' is a higher tier", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TiersSetInDirectoryBuildTargets_LargeSupportReferencedBySmallTests_FailsWithSyt0002Async()
    {
        // The package targets are imported before Directory.Build.targets: a tier set there must still be stamped and read.
        using Consumer consumer = package.CreateConsumer("TierReference");
        TierBuilds.WriteBuildTargets(
            consumer,
            "<Sy11aTestTier Condition=\"'$(MSBuildProjectName)'=='Support'\">large</Sy11aTestTier>"
            + "<Sy11aTestTier Condition=\"'$(IsTestProject)'=='true'\">small</Sy11aTestTier>");

        CommandResult result = await consumer.RunAsync("build", "Tests/Tests.csproj");

        AssertSyt0002NamesSupport(result);
        Assert.Contains("Sy11aTestTier 'large' is a higher tier", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReferencingAProductionLibraryWithoutTheMetadata_BuildsCleanAsync()
    {
        CommandResult result = await BuildAsync(string.Empty, TierBuilds.Props("small"), xunit3: true);

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.DoesNotContain("SYT000", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TierDeclaredWithTrailingWhitespaceOnTheSupport_IsStillSeenAsLargeAsync()
    {
        CommandResult result = await BuildAsync(
            TierBuilds.Props(TierBuilds.Padded("large")) + TierBuilds.ShowTier,
            TierBuilds.Props("small"));

        Assert.Contains("Tier=[large ]", result.Output, StringComparison.Ordinal);
        AssertSyt0002NamesSupport(result);
        Assert.Contains("Sy11aTestTier 'large' is a higher tier", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SupportCarryingTwoTierValues_FailsWithSyt0002AsConflictingAsync()
    {
        // `small` is declared in source, the build stamps `large` next to it.
        CommandResult result = await BuildAsync(TierBuilds.Props("large") + TierAttribute("small"), TierBuilds.Props("small"));

        AssertSyt0002NamesSupport(result);
        Assert.Contains("metadata conflicts", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SupportCarryingAnInvalidTierValue_FailsWithSyt0002Async()
    {
        CommandResult result = await BuildAsync(TierAttribute("huge"), TierBuilds.Props("small"));

        AssertSyt0002NamesSupport(result);
        Assert.Contains("'huge' is not one of small, medium or large", result.Output, StringComparison.Ordinal);
    }
}
