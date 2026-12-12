using System.Text.Json.Nodes;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>check --changed --workspace</c> and the metric no-growth rule (0006 R-060 to R-063, R-012, scenario S-6): a touched method is held to the
/// cyclomatic complexity threshold of 15 only when it is new or was within it at the base, and may not grow when it was over it; the
/// other metrics are report-only. SYA0101 and SYA0107 have warn effect in the shipped policy (0006 step 4): a touched method that
/// breaks the rule is a warning on the change and the run stays clean.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ArchProfileMetricTests
{
    private const string CyclomaticComplexityFix = ". Fix: split the method into smaller ones that each make one decision, or replace branch chains with a lookup or polymorphism.";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<ProfileWorkspaceFixture> BaseAsync(string source, params (string Path, string Content)[] files)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, source, Token);
        fixture.WriteManifest(MetricSource.Manifest);
        foreach ((string path, string content) in files)
        {
            fixture.WriteRepositoryFile(path, content);
        }

        await fixture.CommitBaseAsync(Token);
        return fixture;
    }

    private static List<JsonNode> Findings(JsonNode report, string list) => [.. report[list]!.AsArray().Select(f => f!)];

    private static string Text(JsonNode node, string property) => node[property]!.GetValue<string>();

    // Passing means no gating metric finding at all: none failing and none in `warnings` either.
    private static void AssertPasses(CommandRun run, JsonNode report)
    {
        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(Findings(report, "failing"));
        Assert.Null(report["warnings"]);
    }

    private static JsonNode AssertWarns(CommandRun run, JsonNode report, string ruleId)
    {
        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal("clean", Text(report, "status"));
        Assert.Empty(Findings(report, "failing"));
        JsonNode finding = Assert.Single(Findings(report, "warnings"));
        Assert.Equal((ruleId, "quality", "warn"), (Text(finding, "ruleId"), Text(finding, "kind"), Text(finding, "effect")));
        return finding;
    }

    // Checks the fixture's working tree and expects it to pass (AssertPasses). Returns the report.
    private static async Task<JsonNode> PassesAsync(ProfileWorkspaceFixture fixture)
    {
        (CommandRun run, JsonNode report) = await fixture.CheckChangedAsync(Token);
        AssertPasses(run, report);
        return report;
    }

    // Checks the fixture's working tree and expects one ruleId warning (AssertWarns) in the file at path whose message contains
    // messagePart. Returns the warning.
    private static async Task<JsonNode> WarnsInAsync(ProfileWorkspaceFixture fixture, string ruleId, string path, string messagePart)
    {
        (CommandRun run, JsonNode report) = await fixture.CheckChangedAsync(Token);
        JsonNode finding = AssertWarns(run, report, ruleId);
        Assert.Equal(path, Text(finding, "path"));
        Assert.Contains(messagePart, Text(finding, "message"), StringComparison.Ordinal);
        return finding;
    }

    // App/Code.cs with one method M: `branches` branches and the parameters.
    private static string MethodClass(int branches, string parameters = "int x") => MetricSource.Class(MetricSource.Method("M", branches, parameters));

    // The common change: App/Code.cs is committed as `baseSource`, rewritten as `headSource`, then checked.
    private static async Task<(CommandRun Run, JsonNode Report)> CheckChangeAsync(string baseSource, string headSource)
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(baseSource);
        fixture.WriteRepositoryFile("App/Code.cs", headSource);
        return await fixture.CheckChangedAsync(Token);
    }

    private static JsonNode AssertWarns(CommandRun run, JsonNode report, string ruleId, string message)
    {
        JsonNode finding = AssertWarns(run, report, ruleId);
        Assert.Equal(message + (ruleId is "SYA0101" ? CyclomaticComplexityFix : string.Empty), Text(finding, "message"));
        return finding;
    }

    [Fact]
    public async Task S6_AMethodOverTheLimitAtTheBaseThatGrowsIsASya0107WarningWithItsBaseValueAsync()
    {
        (CommandRun run, JsonNode report) = await CheckChangeAsync(MethodClass(30), MethodClass(31));

        JsonNode finding = AssertWarns(run, report, "SYA0107", "'Shop.Web.C.M(int)' has a cyclomatic complexity of 32, up from 31 at base (limit 15)");
        Assert.Equal("base", Text(report, "baseRef"));
        Assert.Equal("App/Code.cs", Text(finding, "path"));
    }

    [Fact]
    public async Task Check_NewLogicExtractedIntoAMethodWithinTheLimitLeavesTheBigMethodUngrownAndCleanAsync()
    {
        (CommandRun run, JsonNode report) = await CheckChangeAsync(
            MetricSource.Class(MetricSource.Method("Big", 30)),
            MetricSource.Class(MetricSource.Method("Big", 30, body: "            y += Extra(x);\n"), MetricSource.Method("Extra", 8)));

        AssertPasses(run, report);
    }

    [Fact]
    public async Task Sya0101_ANewMethodOverTheLimitWarnsAsync()
    {
        (CommandRun run, JsonNode report) = await CheckChangeAsync(
            MetricSource.Class(MetricSource.Method("Small", 3)),
            MetricSource.Class(MetricSource.Method("Small", 3), MetricSource.Method("Big", 20)));

        _ = AssertWarns(run, report, "SYA0101", "'Shop.Web.C.Big(int)' has a cyclomatic complexity of 21, over the limit of 15");
    }

    [Fact]
    public async Task Sya0101_AMethodWithinTheLimitAtTheBasePushedOverItWarnsAsync()
    {
        (CommandRun run, JsonNode report) = await CheckChangeAsync(MethodClass(10), MethodClass(20));

        _ = AssertWarns(run, report, "SYA0101", "'Shop.Web.C.M(int)' has a cyclomatic complexity of 21, over the limit of 15");
    }

    [Fact]
    public async Task Check_AMethodOverTheLimitAtTheBaseMadeSimplerPassesAsync()
    {
        (CommandRun run, JsonNode report) = await CheckChangeAsync(MethodClass(30), MethodClass(20));

        AssertPasses(run, report);
    }

    [Fact]
    public async Task Check_ADeletionThatOnlyRemovesBranchesFromAMethodOverTheLimitPassesAsync()
    {
        string baseSource = MetricSource.Class(MetricSource.Method("M", 30));
        using ProfileWorkspaceFixture fixture = await BaseAsync(baseSource);
        fixture.WriteRepositoryFile("App/Code.cs", baseSource.Replace(MetricSource.Branches(30), MetricSource.Branches(25), StringComparison.Ordinal));

        JsonNode report = await PassesAsync(fixture);

        Assert.Equal(1, report["changedFiles"]!.GetValue<int>());
    }

    [Fact]
    public async Task Check_DeletingACommentLineInAMethodOverTheLimitLeavesItsComplexityUnchangedAndPassesAsync()
    {
        string commented = MetricSource.Class(MetricSource.Method("M", 30, body: "            // a comment\n"));
        using ProfileWorkspaceFixture fixture = await BaseAsync(commented);
        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Method("M", 30)));

        JsonNode report = await PassesAsync(fixture);

        Assert.Equal(1, report["changedFiles"]!.GetValue<int>());
    }

    [Fact]
    public async Task Sya0101_AChangedSignatureOfAMethodOverTheLimitMakesItNewAsync()
    {
        (CommandRun run, JsonNode report) = await CheckChangeAsync(MethodClass(30), MethodClass(30, "int x, int z"));

        _ = AssertWarns(run, report, "SYA0101", "'Shop.Web.C.M(int, int)' has a cyclomatic complexity of 31, over the limit of 15");
    }

    [Fact]
    public async Task Sya0107_ARenamedFileIsComparedWithItsBaseThroughTheOldPathAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(MetricSource.Class(MetricSource.Method("M", 30)));
        await fixture.GitAsync(Token, "mv", "App/Code.cs", "App/Renamed.cs");
        fixture.WriteRepositoryFile("App/Renamed.cs", MetricSource.Class(MetricSource.Method("M", 31)));

        _ = await WarnsInAsync(fixture, "SYA0107", "App/Renamed.cs", "up from 31 at base");
    }

    [Fact]
    public async Task Sya0101_AWholeNewFileWithAMethodOverTheLimitWarnsAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(MetricSource.Class(MetricSource.Method("Small", 3)));
        fixture.WriteRepositoryFile("App/Fresh.cs", MetricSource.Class(MetricSource.Method("Big", 20)).Replace("class C", "class Fresh", StringComparison.Ordinal));

        _ = await WarnsInAsync(fixture, "SYA0101", "App/Fresh.cs", "'Shop.Web.Fresh.Big(int)'");
    }

    [Fact]
    public async Task Check_AClassCouplingOverTheLimitOfATouchedMethodIsSya0103NearbyAndNeverFailingAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(
            MetricSource.Class(MetricSource.Method("M", 2, body: MetricSource.Coupling(3))),
            ("App/Types.cs", MetricSource.Types(40)));
        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Method("M", 2, body: MetricSource.Coupling(40))));

        JsonNode report = await PassesAsync(fixture);

        JsonNode nearby = Assert.Single(Findings(report, "nearby"), f => Text(f, "ruleId") is "SYA0103");
        Assert.Equal("warning", Text(nearby, "level"));
    }

    [Fact]
    public async Task Check_AMaintainabilityIndexUnderTheLimitOfATouchedMethodIsSya0102NearbyAndNeverFailingAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(MetricSource.Class(MetricSource.Method("M", 2, body: MetricSource.Statements(5))));
        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Method("M", 2, body: MetricSource.Statements(1500))));

        JsonNode report = await PassesAsync(fixture);

        List<JsonNode> nearby = [.. Findings(report, "nearby").Where(f => Text(f, "ruleId") is "SYA0102")];
        Assert.NotEmpty(nearby);
        Assert.All(nearby, f => Assert.Equal("warning", Text(f, "level")));
    }

    [Fact]
    public async Task Sya0107_WarnsEvenWhenTheLineOfTheMethodsIdentifierIsUnchangedAsync()
    {
        string head = MetricSource.Class(MetricSource.Method("M", 31));
        using ProfileWorkspaceFixture fixture = await BaseAsync(MetricSource.Class(MetricSource.Method("M", 30)));
        fixture.WriteRepositoryFile("App/Code.cs", head);

        JsonNode finding = await WarnsInAsync(fixture, "SYA0107", "App/Code.cs", "up from 31 at base");

        Assert.Equal(CheckFixtures.LineIn(head, "int M(int x)"), finding["startLine"]!.GetValue<int>());
        Assert.NotEqual(CheckFixtures.LineIn(head, "if (x == 31)"), finding["startLine"]!.GetValue<int>());
    }

    [Fact]
    public async Task Check_ATouchedExpressionBodiedGetterOverTheLimitWithUnchangedComplexityPassesAsync()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(MetricSource.Class(MetricSource.Getter("0")));
        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Getter("99")));

        JsonNode report = await PassesAsync(fixture);

        Assert.Equal(1, report["changedFiles"]!.GetValue<int>());
    }

    [Fact]
    public async Task CheckFull_TheOutputOfAFullRunHasNoSya0107Async()
    {
        using ProfileWorkspaceFixture fixture = await BaseAsync(MetricSource.Class(MetricSource.Method("M", 30)));
        fixture.WriteRepositoryFile("architecture.yaml", MetricSource.Manifest);
        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Method("M", 31)));

        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--full", Path.Combine(fixture.Repository, "Fixture.slnx"));

        Assert.DoesNotContain("SYA0107", run.Output + run.Error, StringComparison.Ordinal);
        Assert.True(run.ExitCode is 0 or 1, run.Describe());
    }
}
