using Xunit;

namespace Sy11a.Analyzers.Tests;

/// <summary>
/// SYT0001 (a test project or test support needs a valid Sy11aTestTier) and the assembly stamp (R-027, R-028),
/// built as consumers of the packed package.
/// </summary>
public sealed class TestTierProjectTests(PackageFixture package)
{
    private const string Project = "TierProject";

    private async Task<CommandResult> BuildAsync(string extra, Action<Consumer>? inspect = null, bool xunit3 = false)
    {
        using Consumer consumer = package.CreateConsumer(Project);
        if (xunit3)
        {
            TierBuilds.UseCentralPackages(consumer);
            TierBuilds.AddXunit3Test(consumer.ProjectDirectory, Project);
            extra += TierBuilds.Xunit3;
        }

        TierBuilds.Extend(Path.Combine(consumer.ProjectDirectory, Project + ".csproj"), extra);

        CommandResult result = await consumer.RunAsync("build");

        inspect?.Invoke(consumer);
        return result;
    }

    [Fact]
    public async Task TestProject_WithoutATier_FailsWithSyt0001Async()
    {
        CommandResult result = await BuildAsync(TierBuilds.Props(tier: null, isTestProject: true));

        TierBuilds.AssertFailedWith(result, "SYT0001");
        Assert.Contains("found ''", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestProject_WithAnEmptyTier_FailsWithSyt0001Async()
    {
        CommandResult result = await BuildAsync(TierBuilds.Props(tier: string.Empty, isTestProject: true));

        TierBuilds.AssertFailedWith(result, "SYT0001");
    }

    [Theory]
    [InlineData("Small")]
    [InlineData("huge")]
    public async Task TestProject_WithAnInvalidTier_FailsWithSyt0001NamingTheValueAsync(string tier)
    {
        CommandResult result = await BuildAsync(TierBuilds.Props(tier, isTestProject: true));

        TierBuilds.AssertFailedWith(result, "SYT0001");
        Assert.Contains($"found '{tier}'", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("small")]
    [InlineData("medium")]
    [InlineData("large")]
    public async Task TestProject_WithAValidTier_BuildsCleanAsync(string tier)
    {
        // On the canonical shape (xunit.v3 on MTP, version from Directory.Packages.props), so SYT0003 to SYT0006 stay quiet.
        CommandResult result = await BuildAsync(TierBuilds.Props(tier, isTestProject: true), xunit3: true);

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.DoesNotContain("SYT000", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Library_WithoutATier_BuildsCleanAsync()
    {
        CommandResult result = await BuildAsync(string.Empty);

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.DoesNotContain("SYT000", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Library_WithAnInvalidTier_FailsWithSyt0001Async()
    {
        CommandResult result = await BuildAsync(TierBuilds.Props("huge"));

        TierBuilds.AssertFailedWith(result, "SYT0001");
    }

    [Theory]
    [InlineData("small", false)]
    [InlineData("medium", false)]
    [InlineData("large", false)]
    [InlineData("small", true)]
    [InlineData("large", true)]
    public async Task BuiltAssembly_CarriesTheTierAsAssemblyMetadataAsync(string tier, bool generateAssemblyInfoOff)
    {
        string more = generateAssemblyInfoOff ? "<GenerateAssemblyInfo>false</GenerateAssemblyInfo>" : string.Empty;
        string version = generateAssemblyInfoOff ? "<ItemGroup><Compile Include=\"Usage/AssemblyVersion.cs\" /></ItemGroup>" : string.Empty;
        List<(string Key, string Value)>? metadata = null;

        CommandResult result = await BuildAsync(
            TierBuilds.Props(tier, more: more) + version,
            consumer =>
            {
                string dll = Path.Combine(consumer.ProjectDirectory, "bin", "Debug", "net11.0", Project + ".dll");
                metadata = File.Exists(dll) ? TierBuilds.ReadAssemblyMetadata(dll) : null;
            });

        Assert.True(result.ExitCode is 0, result.Describe());
        Assert.NotNull(metadata);
        Assert.Equal(("Sy11aTestTier", tier), Assert.Single(metadata));
    }

    [Theory]
    [InlineData("Small")]
    [InlineData("x\")] public class Injected { } //")]
    public async Task InvalidTier_IsNotStampedAndFailsWithSyt0001NotACompilerErrorAsync(string tier)
    {
        bool stampExists = true;

        CommandResult result = await BuildAsync(
            TierBuilds.Props(tier),
            consumer => stampExists = File.Exists(Path.Combine(consumer.ProjectDirectory, "obj", "Debug", "net11.0", "Sy11a.TestTier.g.cs")));

        TierBuilds.AssertFailedWith(result, "SYT0001");
        TierBuilds.AssertNoCompilerErrors(result);
        Assert.False(stampExists, "a stamp file was generated for an invalid tier");
    }
}
