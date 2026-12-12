using System.Text;
using System.Text.Json.Nodes;
using static Sy11a.Arch.Tests.VerdictFixtures;

namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>check --changed --workspace</c> and the operator's <c>verdicts.yaml</c> (0006 R-080 to R-082): a verdict copied from a failing finding's
/// symbol and body hash accepts the finding on the next run, expires when the member changes or goes, and arch applies only its own rule IDs.
/// A warn-effect finding (SYA0107, 0006 step 4) is never a verdict's to accept.
/// Run in this process through the command tree, on small git repositories with a committed <c>base</c> branch.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ArchProfileVerdictTests
{
    private const string Sya0005Member = "public Shop.DataAccess.Repo New = null!;";

    private const string ReasonText = "the vendor API forces it";

    private const string WrongHash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<(CommandRun Run, JsonNode Report)> CheckAsync(ProfileWorkspaceFixture fixture)
    {
        CommandRun run = await WorkspaceRunner.RunAsync(Token, "check", "--changed", "--workspace", fixture.Workspace);
        JsonNode report = JsonNode.Parse(await File.ReadAllTextAsync(LatestReportPath(fixture.Workspace), Token))!;
        return (run, report);
    }

    private static List<JsonNode> List(JsonNode report, string name) => [.. report[name]!.AsArray().Select(f => f!)];

    private static string Text(JsonNode node, string property) => node[property]!.GetValue<string>();

    private static string VerdictsPath(ProfileWorkspaceFixture fixture) => Path.Combine(fixture.Workspace, "verdicts.yaml");

    private static async Task AssertOperatorFilesUntouchedAsync(ProfileWorkspaceFixture fixture, string expectedVerdicts)
    {
        Assert.Equal(Encoding.UTF8.GetBytes(expectedVerdicts), await File.ReadAllBytesAsync(VerdictsPath(fixture), Token));
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "verdicts.proposed.yaml")));
    }

    private static async Task<ProfileWorkspaceFixture> MetricBaseAsync(int branches)
    {
        ProfileWorkspaceFixture fixture = await ProfileWorkspaceFixture.CreateAsync(ProfileWorkspaceFixture.DefaultProject, MetricSource.Class(MetricSource.Method("M", branches)), Token);
        fixture.WriteManifest(MetricSource.Manifest);
        await fixture.CommitBaseAsync(Token);
        return fixture;
    }

    // SYA0107 has warn effect in the shipped policy (0006 step 4): the finding is a warning, and the verdict pass, which resolves
    // failing findings only, gives it no symbol and no body hash.
    [Fact]
    public async Task Sya0107_IsAWarningWithoutASymbolOrBodyHashAndTheRunIsCleanAsync()
    {
        using ProfileWorkspaceFixture fixture = await MetricBaseAsync(30);
        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Method("M", 31)));

        (CommandRun run, JsonNode report) = await CheckAsync(fixture);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal("clean", Text(report, "status"));
        Assert.Empty(List(report, "failing"));
        JsonNode warning = Assert.Single(List(report, "warnings"));
        Assert.Equal(("SYA0107", "quality", "warn"), (Text(warning, "ruleId"), Text(warning, "kind"), Text(warning, "effect")));
        Assert.Null(warning["symbol"]);
        Assert.Null(warning["bodyHash"]);
        Assert.Null(report["accepted"]);
        Assert.Null(report["expiredVerdicts"]);
        Assert.Contains("## Warnings on changed lines", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sya0107_AVerdictForAMemberThatIsRenamedIsListedAsExpiredBecauseTheRuleWarnsAndTheFindingWarnsAsync()
    {
        const string Symbol = "M:Shop.Web.C.M(System.Int32)~System.Int32";
        using ProfileWorkspaceFixture fixture = await MetricBaseAsync(30);
        await File.WriteAllTextAsync(VerdictsPath(fixture), Yaml(("SYA0107", Symbol, WrongHash, ReasonText, "2026-10-17")), Token);

        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Method("Renamed", 31)));
        (CommandRun run, JsonNode report) = await CheckAsync(fixture);

        Assert.True(run.ExitCode is 0, run.Describe());
        JsonNode expired = Assert.Single(List(report, "expiredVerdicts"));
        Assert.Equal(("SYA0107", Symbol, "rule warns in profile mode"), (Text(expired, "rule"), Text(expired, "symbol"), Text(expired, "state")));
        Assert.Null(report["accepted"]);
        Assert.Empty(List(report, "failing"));
        Assert.NotEmpty(List(report, "warnings"));
    }

    [Fact]
    public async Task Sya0005_AVerdictCopiedFromTheFailingFindingAcceptsItThenExpiresAsChangedWhenTheMemberChangesAsync()
    {
        using ProfileWorkspaceFixture fixture = await DebtBaseAsync(DebtProject(), Sya0005Class(string.Empty));
        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member));

        (CommandRun first, JsonNode firstReport) = await CheckAsync(fixture);

        Assert.True(first.ExitCode is 1, first.Describe());
        JsonNode failing = Assert.Single(List(firstReport, "failing"));
        Assert.Equal("SYA0005", Text(failing, "ruleId"));
        string symbol = Text(failing, "symbol");
        string bodyHash = Text(failing, "bodyHash");
        Assert.Equal("F:Shop.Web.B.New", symbol);
        Assert.Matches("^sha256:[0-9a-f]{64}$", bodyHash);

        string yaml = Yaml(("SYA0005", symbol, bodyHash, ReasonText, "2026-10-17"));
        await File.WriteAllTextAsync(VerdictsPath(fixture), yaml, Token);
        (CommandRun accepted, JsonNode acceptedReport) = await CheckAsync(fixture);

        Assert.True(accepted.ExitCode is 0, accepted.Describe());
        Assert.Equal("clean", Text(acceptedReport, "status"));
        JsonNode item = Assert.Single(List(acceptedReport, "accepted"));
        Assert.Equal("SYA0005", Text(item["finding"]!, "ruleId"));
        Assert.Equal(ReasonText, Text(item, "reason"));
        await AssertOperatorFilesUntouchedAsync(fixture, yaml);

        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member.Replace("null!", "default!", StringComparison.Ordinal)));
        (CommandRun changed, JsonNode changedReport) = await CheckAsync(fixture);

        Assert.True(changed.ExitCode is 1, changed.Describe());
        Assert.Equal("changed", Text(Assert.Single(List(changedReport, "expiredVerdicts")), "state"));
        Assert.Equal("SYA0005", Text(Assert.Single(List(changedReport, "failing")), "ruleId"));
    }

    [Fact]
    public async Task Sya0005_AVerdictForAMemberThatIsRenamedExpiresAsGoneAsync()
    {
        using ProfileWorkspaceFixture fixture = await DebtBaseAsync(DebtProject(), Sya0005Class(string.Empty));
        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member));
        (_, JsonNode firstReport) = await CheckAsync(fixture);
        JsonNode failing = Assert.Single(List(firstReport, "failing"));
        await File.WriteAllTextAsync(VerdictsPath(fixture), Yaml(("SYA0005", Text(failing, "symbol"), Text(failing, "bodyHash"), ReasonText, "2026-10-17")), Token);

        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member.Replace("New", "Newer", StringComparison.Ordinal)));
        (CommandRun run, JsonNode report) = await CheckAsync(fixture);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal("gone", Text(Assert.Single(List(report, "expiredVerdicts")), "state"));
        Assert.Null(report["accepted"]);
    }

    [Fact]
    public async Task Check_ALintOwnedVerdictIsNeitherListedNorAppliedByArchAsync()
    {
        using ProfileWorkspaceFixture fixture = await DebtBaseAsync(DebtProject(), Sya0005Class(string.Empty));
        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member));
        (_, JsonNode firstReport) = await CheckAsync(fixture);
        JsonNode failing = Assert.Single(List(firstReport, "failing"));
        string yaml = Yaml(
            ("CA1822", "M:Shop.Web.B.Gone", "sha256:" + new string('1', 64), ReasonText, "2026-10-17"),
            ("CA1822", Text(failing, "symbol"), Text(failing, "bodyHash"), ReasonText, "2026-10-17"));
        await File.WriteAllTextAsync(VerdictsPath(fixture), yaml, Token);

        (CommandRun run, JsonNode report) = await CheckAsync(fixture);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Null(report["expiredVerdicts"]);
        Assert.Null(report["accepted"]);
        Assert.Equal("SYA0005", Text(Assert.Single(List(report, "failing")), "ruleId"));
        Assert.DoesNotContain("Expired verdicts", run.Output, StringComparison.Ordinal);
        await AssertOperatorFilesUntouchedAsync(fixture, yaml);
    }

    [Fact]
    public async Task Check_AMalformedVerdictsFileIsExitTwoWithAWorkspaceProblemAndTheSolutionIsNotLoadedAsync()
    {
        using ProfileWorkspaceFixture fixture = await DebtBaseAsync(DebtProject(), Sya0005Class(string.Empty));
        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member));
        const string Malformed = "verdicts:\n  - rule: SYA0005\n    symbol: \"F:Shop.Web.B.New\"\n    colour: red\n";
        await File.WriteAllTextAsync(VerdictsPath(fixture), Malformed, Token);

        (CommandRun run, JsonNode report) = await CheckAsync(fixture);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal("error", Text(report, "status"));
        JsonNode problem = Assert.Single(List(report, "problems"));
        Assert.Equal("SY-WORKSPACE", Text(problem, "id"));
        Assert.False(Directory.Exists(Path.Combine(fixture.Repository, "App", "obj")), "the solution was loaded.");
        await AssertOperatorFilesUntouchedAsync(fixture, Malformed);
    }

    [Fact]
    public async Task Check_WithoutVerdictsAndWithoutAFailingCSharpFindingTheReportHasNoVerdictKeysAsync()
    {
        using ProfileWorkspaceFixture fixture = await MetricBaseAsync(3);
        fixture.WriteRepositoryFile("App/Code.cs", MetricSource.Class(MetricSource.Method("M", 3), "        // a comment\n"));

        (CommandRun run, JsonNode report) = await CheckAsync(fixture);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Null(report["accepted"]);
        Assert.Null(report["expiredVerdicts"]);
        Assert.False(File.Exists(VerdictsPath(fixture)));
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "verdicts.proposed.yaml")));
    }

    [Fact]
    public async Task Check_AFailingFindingWithoutVerdictsCarriesItsSymbolAndBodyHashButNoVerdictListsAsync()
    {
        using ProfileWorkspaceFixture fixture = await DebtBaseAsync(DebtProject(), Sya0005Class(string.Empty));
        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member));

        (_, JsonNode report) = await CheckAsync(fixture);

        JsonNode failing = Assert.Single(List(report, "failing"));
        Assert.Matches("^sha256:[0-9a-f]{64}$", Text(failing, "bodyHash"));
        Assert.False(string.IsNullOrEmpty(Text(failing, "symbol")));
        Assert.Null(report["accepted"]);
        Assert.Null(report["expiredVerdicts"]);
        Assert.False(File.Exists(VerdictsPath(fixture)));
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "verdicts.proposed.yaml")));
    }

    [Fact]
    public async Task Sya0005_AVerdictHoldsInAProjectThatTargetsTwoFrameworksAsync()
    {
        string project = DebtProject().Replace("<TargetFramework>net10.0</TargetFramework>", "<TargetFrameworks>net10.0;net9.0</TargetFrameworks>", StringComparison.Ordinal);
        using ProfileWorkspaceFixture fixture = await DebtBaseAsync(project, Sya0005Class(string.Empty));
        fixture.WriteRepositoryFile("App/Web/B.cs", Sya0005Class(Sya0005Member));
        (_, JsonNode firstReport) = await CheckAsync(fixture);
        JsonNode failing = Assert.Single(List(firstReport, "failing").DistinctBy(f => Text(f, "symbol"), StringComparer.Ordinal));
        await File.WriteAllTextAsync(VerdictsPath(fixture), Yaml(("SYA0005", Text(failing, "symbol"), Text(failing, "bodyHash"), ReasonText, "2026-10-17")), Token);

        (CommandRun run, JsonNode report) = await CheckAsync(fixture);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Null(report["expiredVerdicts"]);
        Assert.NotEmpty(List(report, "accepted"));
    }
}
