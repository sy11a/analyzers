using System.Globalization;
using System.Text.Json;

namespace Sy11a.Arch.Tests;

/// <summary>
/// A nothing-affected <c>sy11a-arch check --affected</c> run against real MSBuild (#1405): the whole-solution passes
/// (SYA1003) still run on an empty selection, so an error they report exits 1 with status <c>findings</c>, and the
/// <c>nothing-affected</c> status and exit 0 are kept only while the findings are clean. The reference checks
/// (SYA1001, SYA1002, SYA1004) are narrowed to no project on such a run.
/// </summary>
public sealed class CheckNothingAffectedTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string SarifOf(TempDirectory directory) => directory.Combine("artifacts", "sy11a-arch", "check.sarif");

    [Theory]
    [InlineData("docs/x.md")]
    [InlineData(null)]
    public async Task Check_ANothingAffectedRunOnANamespaceCycleExitsOneWithOnlyTheCycleAsFindingsAsync(string? unownedChange)
    {
        using TempDirectory directory = new();
        string solution = await CheckFixtures.SplitNamespaceRepositoryAsync(directory, Token);
        WriteUnownedChange(directory, unownedChange);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        SarifResult cycle = Assert.Single(report.Of("SYA1003"));
        Assert.Contains("Acme.Orders", cycle.Message, StringComparison.Ordinal);
        Assert.Contains("Acme.Shipping", cycle.Message, StringComparison.Ordinal);
        Assert.Empty(report.Of("SYA1001"));
        Assert.All(report.Results, result => Assert.Equal("SYA1003", result.RuleId));
        Assert.Empty(report.ProblemIds);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(SarifOf(directory), Token));
        JsonElement properties = PropertiesOf(document);
        Assert.False(properties.TryGetProperty("sy11a.selectedProjects", out _), run.Describe());
        Assert.False(properties.TryGetProperty("sy11a.fullReason", out _), run.Describe());
        Assert.Equal("findings", properties.GetProperty("sy11a.status").GetString());
        Assert.Equal(1, properties.GetProperty("sy11a.exitCode").GetInt32());
        int rules = report.Results.Select(r => r.RuleId).Distinct(StringComparer.Ordinal).Count();
        string header = $"sy11a-arch: {Plural(report.Results.Count, "finding")} in {Plural(rules, "rule")}";
        Assert.Contains(header, run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing affected", run.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docs/x.md")]
    [InlineData(null)]
    public async Task Check_ANothingAffectedRunOnAnUnusedReferenceChecksNoProjectAndStaysNothingAffectedAsync(string? unownedChange)
    {
        using TempDirectory directory = new();
        string solution = CheckFixtures.ReferenceForLater(directory, CheckFixtures.AppDoesNotUseCore);
        await CommitAsync(directory);
        WriteUnownedChange(directory, unownedChange);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Empty(report.Of("SYA1001"));
        Assert.Empty(report.Of("SYA1002"));
        Assert.Empty(report.Of("SYA1004"));
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(SarifOf(directory), Token));
        Assert.Equal("nothing-affected", PropertiesOf(document).GetProperty("sy11a.status").GetString());
        Assert.Contains("sy11a-arch: nothing affected", run.Output, StringComparison.Ordinal);
    }

    // The AppDoesNotUseCore fixture above has no test project, so its empty SYA1004 holds whether SYA1004 is narrowed or
    // not. RepositoryReadChecksTests' fixture has a test project with an undeclared repository read: --full reports it as a
    // SYA1004, and a nothing-affected run checks no project, so it reports none. Its manifest names namespaces the solution
    // lacks, so the whole-solution passes report SYA1101/SYA1102 warnings on both runs and the run exits 1 on them (#1405):
    // the nothing-affected report is the full report without the SYA1004.
    [Theory]
    [InlineData("docs/x.md")]
    [InlineData(null)]
    public async Task Check_ANothingAffectedRunOnAnUndeclaredRepositoryReadChecksNoProjectAsync(string? unownedChange)
    {
        using TempDirectory directory = new();
        string solution = RepositoryReadChecksTests.Fixture(
            directory,
            ("Undeclared.Tests", string.Empty, RepositoryReadChecksTests.SourceReading("Path.Combine(RepositoryRoot.Find(), \"catalog\", \"rules.json\")")));
        await CommitAsync(directory);
        CommandRun full = await ArchTool.RunAsync(directory.Path, Token, "check", "--full", solution);
        Assert.True(full.ExitCode is 1, full.Describe());
        SarifReport fullReport = await SarifReport.ReadAsync(SarifOf(directory), Token);
        _ = Assert.Single(fullReport.Of("SYA1004"));
        WriteUnownedChange(directory, unownedChange);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Empty(report.Of("SYA1004"));
        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal(
            RuleIdsOf(fullReport).Where(id => id is not "SYA1004"),
            RuleIdsOf(report),
            StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("docs/x.md")]
    [InlineData(null)]
    public async Task Check_ANothingAffectedRunOnACleanTreeStaysNothingAffectedWithExitZeroAsync(string? unownedChange)
    {
        using TempDirectory directory = new();
        string solution = FixtureSolutions.LayeredWithManifest(directory);
        await CommitAsync(directory);
        WriteUnownedChange(directory, unownedChange);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "check", "--affected", "--base", "HEAD", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(SarifOf(directory), Token));
        JsonElement properties = PropertiesOf(document);
        Assert.Equal("nothing-affected", properties.GetProperty("sy11a.status").GetString());
        Assert.Equal(0, properties.GetProperty("sy11a.exitCode").GetInt32());
        Assert.Contains("sy11a-arch: nothing affected", run.Output, StringComparison.Ordinal);
        SarifReport report = await SarifReport.ReadAsync(SarifOf(directory), Token);
        Assert.Empty(report.Results);
    }

    private static async Task CommitAsync(TempDirectory directory)
    {
        _ = directory.WriteFile(".gitignore", "bin/\nobj/\nartifacts/\n");
        await ReportFixtures.GitAsync(directory, Token, "init", "-q");
        await ReportFixtures.CommitAllAsync(directory, "fixture", Token);
    }

    private static void WriteUnownedChange(TempDirectory directory, string? unownedChange)
    {
        if (unownedChange is null)
        {
            return;
        }

        _ = directory.WriteFile(unownedChange, "# not in any project\n");
    }

    private static IEnumerable<string> RuleIdsOf(SarifReport report) =>
        report.Results.Select(result => result.RuleId).Order(StringComparer.Ordinal);

    private static JsonElement PropertiesOf(JsonDocument document) =>
        document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties");

    private static string Plural(int count, string noun) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count is 1 ? string.Empty : "s");
}
