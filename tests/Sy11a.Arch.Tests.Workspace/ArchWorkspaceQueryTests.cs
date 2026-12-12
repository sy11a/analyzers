namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>pack</c>, <c>pack --diff</c>, <c>rules</c>, <c>similar</c> and <c>refs</c> with <c>--workspace</c> (0006 R-050, R-061, R-062): the manifest comes from the workspace,
/// the header says <c>profile</c>, the per-symbol metric debt is dropped, and three of the four metric keys are report only. The repository root holds a manifest that does not parse and a <c>Directory.Build.props</c> with another policy version,
/// so a read of either would end the run.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ArchWorkspaceQueryTests
{
    private const string TargetMessage = "sy11a-arch: --workspace cannot be combined with a target; the target comes from gate.json";

    internal const string DebtEdge = "- Core -> [L:Legacy] [migration] debt";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<WorkspaceScenario> CreateAsync()
    {
        WorkspaceScenario scenario = await WorkspaceScenario.CreateAsync(WorkspaceScenario.UnreadableManifest, WorkspaceScenario.Manifest, Token);
        scenario.Fixture.WriteRepositoryFile("Directory.Build.props", WorkspaceScenario.OtherPolicyProps);
        return scenario;
    }

    internal static string[] Arguments(string name, WorkspaceScenario scenario, params string[] extra)
    {
        return name switch
        {
            "pack" => ["pack", scenario.CodePath, "--workspace", scenario.Workspace, .. extra],
            "pack-diff" => ["pack", "--diff", "--base", "base", "--workspace", scenario.Workspace, .. extra],
            "rules" => ["rules", "Shop.Core", "--workspace", scenario.Workspace, .. extra],
            "similar" => ["similar", scenario.CodePath, "--workspace", scenario.Workspace, .. extra],
            "refs" => ["refs", "Shop.Core.Level1", "--workspace", scenario.Workspace, .. extra],
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "unknown command"),
        };
    }

    // The lines of the section titled `title`, without the heading.
    internal static string[] SectionLines(string text, string title)
    {
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        return [.. lines.SkipWhile(line => line != "## " + title).Skip(1).TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal) && line.Length > 0)];
    }

    [Fact]
    public async Task Pack_WithAWorkspaceKeepsTheRuleDebtEdgeAndDropsTheMetricDebtItemsAsync()
    {
        using WorkspaceScenario scenario = await CreateAsync();

        CommandRun run = await WorkspaceRunner.RunAsync(Token, Arguments("pack", scenario));

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] debt = SectionLines(run.Output, "Debt");
        Assert.Contains(DebtEdge, debt, StringComparer.Ordinal);
        Assert.DoesNotContain(debt, line => line.Contains("M:Shop.Core.Hub.Use", StringComparison.Ordinal));
        Assert.DoesNotContain("metric_debt", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_WithAWorkspaceMarksTheMaintainabilityIndexTheClassCouplingAndTheDepthOfInheritanceReportOnlyAsync()
    {
        using WorkspaceScenario scenario = await CreateAsync();

        CommandRun run = await WorkspaceRunner.RunAsync(Token, Arguments("pack", scenario));

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] metrics = SectionLines(run.Output, "Metrics");
        Assert.Contains(metrics, line => line.Contains(": maintainability_index (report only) ", StringComparison.Ordinal));
        Assert.Contains(metrics, line => line.Contains(": class_coupling (report only) ", StringComparison.Ordinal));
        Assert.Contains(metrics, line => line.Contains(": depth_of_inheritance (report only) ", StringComparison.Ordinal));
        string[] complexity = [.. metrics.Where(line => line.Contains(": cyclomatic_complexity", StringComparison.Ordinal))];
        Assert.NotEmpty(complexity);
        Assert.All(complexity, line => Assert.DoesNotContain("report only", line, StringComparison.Ordinal));
        Assert.All(metrics, line => Assert.True(
            line.Contains(": cyclomatic_complexity ", StringComparison.Ordinal) || line.Contains("(report only) ", StringComparison.Ordinal),
            line));
    }

    [Fact]
    public async Task Rules_WithoutAWorkspaceChecksThePolicyVersionFirstAsync()
    {
        // The first premise of the <c>--workspace</c> tests: another policy version really is an error outside profile mode.
        using WorkspaceScenario scenario = await CreateAsync();

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "rules", "Shop.Core", "--target", scenario.Solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-POLICYVERSION", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rules_WithoutAWorkspaceReadsTheRepositoryRootManifestAsync()
    {
        // The second premise: with the policy version in order, the repository root's manifest really is an error when it is read.
        using WorkspaceScenario scenario = await WorkspaceScenario.CreateAsync(WorkspaceScenario.UnreadableManifest, WorkspaceScenario.Manifest, Token);

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "rules", "Shop.Core", "--target", scenario.Solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-MANIFEST", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pack")]
    [InlineData("pack-diff")]
    [InlineData("rules")]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task Workspace_WithATargetIsExitTwoAndPrintsNothingAsync(string name)
    {
        using WorkspaceScenario scenario = await CreateAsync();

        CommandRun run = await WorkspaceRunner.RunAsync(Token, Arguments(name, scenario, "--target", scenario.Solution));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains(TargetMessage, run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Theory]
    [InlineData("pack")]
    [InlineData("pack-diff")]
    [InlineData("rules")]
    [InlineData("similar")]
    [InlineData("refs")]
    public async Task Workspace_InsideTheRepositoryIsExitTwoAndPrintsNothingAsync(string name)
    {
        using WorkspaceScenario scenario = await CreateAsync();
        string inside = Path.Combine(scenario.Repository, "ws");
        scenario.Fixture.WriteGateJson(inside);
        await File.WriteAllTextAsync(Path.Combine(inside, "architecture.yaml"), WorkspaceScenario.Manifest, Token);
        IReadOnlyList<string> before = scenario.Fixture.RepositoryListing();
        string[] arguments = [.. Arguments(name, scenario)];
        arguments[Array.IndexOf(arguments, "--workspace") + 1] = inside;

        CommandRun run = await WorkspaceRunner.RunAsync(Token, arguments);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Empty(run.Output);
        Assert.Equal(before, scenario.Fixture.RepositoryListing());
    }
}
