namespace Sy11a.Git.Tests;

/// <summary>
/// SYG0106 through <c>sy11a-git check</c> in this process (0010 R-052): a scratch repository whose settings set
/// <c>gateSignals</c>, a commit that adds a rule id to the catalog and a planned pull-request title from <c>--title</c>, so that
/// no GitHub is needed. The stub <c>gh</c> is offline, as in the other in-process checks.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class GateSignalsInProcessTests
{
    private const string Settings = """{ "schemaVersion": 1, "git": { "gateSignals": { "catalog": "catalog/rules.json", "globalconfig": ["policy.globalconfig"] } } }""";

    private const string BaseCatalog = """{ "schemaVersion": 1, "rules": [ { "id": "CA1" } ] }""";

    private const string HeadCatalog = """{ "schemaVersion": 1, "rules": [ { "id": "CA1" }, { "id": "SYX0001" } ] }""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<GitFixture> RuleAddedAsync()
    {
        GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", Settings, "chore: settings", Token);
        _ = await fixture.CommitFileAsync("catalog/rules.json", BaseCatalog, "chore: catalog", Token);
        _ = await fixture.CommitFileAsync("policy.globalconfig", "dotnet_diagnostic.CA1.severity = error\n", "chore: policy", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "master");
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("catalog/rules.json", HeadCatalog, "feat: add SYX0001", Token);
        return fixture;
    }

    private static async Task<(GitRun Run, SarifFile Sarif)> CheckAsync(GitFixture fixture, string title)
    {
        string body = Path.Combine(fixture.SideDirectory, "body.md");
        await File.WriteAllTextAsync(body, "A body.\n", Token);
        StubGh gh = StubGh.Offline(Path.Combine(fixture.SideDirectory, "stub"));
        GitRun run = await InProcessGit.RunAsync(
            fixture.WorkDirectory,
            gh,
            Token,
            "check",
            "--title",
            title,
            "--body-file",
            body,
            "--point",
            "pre-create",
            "--branch",
            "feature/x",
            "--head",
            "HEAD",
            "--base",
            "origin/master");
        return (run, SarifFile.Read(Path.Combine(fixture.WorkDirectory, "artifacts", "sy11a-git", "check.sarif")));
    }

    [Fact]
    public async Task A_catalog_that_gains_a_rule_id_under_a_fix_title_is_SYG0106_and_exits_1Async()
    {
        using GitFixture fixture = await RuleAddedAsync();

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: add a rule");

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Contains("SYG0106", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Empty(sarif.ProblemIds);
        Assert.Contains("adds SYX0001", sarif.Text, StringComparison.Ordinal);
        Assert.Contains("feat: add a rule", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_diff_under_a_feat_title_exits_0Async()
    {
        using GitFixture fixture = await RuleAddedAsync();

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "feat: add a rule");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(0, sarif.ResultCount);
    }

    [Fact]
    public async Task A_catalog_that_is_not_json_at_the_head_is_SYG_CATALOG_and_exits_2Async()
    {
        using GitFixture fixture = await RuleAddedAsync();
        _ = await fixture.CommitFileAsync("catalog/rules.json", "{ not json", "fix: break the catalog", Token);

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: x");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-CATALOG", sarif.ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_that_names_a_missing_globalconfig_exits_2_with_SY_SETTINGSAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        const string settings = """{ "schemaVersion": 1, "git": { "gateSignals": { "catalog": "catalog/rules.json", "globalconfig": ["missing/policy.globalconfig"] } } }""";
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", settings, "chore: settings", Token);
        _ = await fixture.CommitFileAsync("catalog/rules.json", BaseCatalog, "chore: catalog", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "master");
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("catalog/rules.json", HeadCatalog, "fix: add SYX0001", Token);

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: add a rule");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-SETTINGS", sarif.ProblemIds, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_globalconfig_renamed_with_the_settings_updated_that_drops_a_none_key_is_SYG0106Async()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", Settings, "chore: settings", Token);
        _ = await fixture.CommitFileAsync("catalog/rules.json", BaseCatalog, "chore: catalog", Token);
        _ = await fixture.CommitFileAsync("policy.globalconfig", "dotnet_diagnostic.CA1.severity = none\ndotnet_diagnostic.CA2.severity = error\n", "chore: policy", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "master");
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.GitAsync(Token, "rm", "--quiet", "policy.globalconfig");
        _ = await fixture.CommitFileAsync("rules.globalconfig", "dotnet_diagnostic.CA2.severity = error\n", "fix: rename the policy", Token);
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", Settings.Replace("policy.globalconfig", "rules.globalconfig", StringComparison.Ordinal), "fix: name it", Token);

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: rename the policy");

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Contains("SYG0106", sarif.RuleIds, StringComparer.Ordinal);
        Assert.Contains("drops the none setting of CA1", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_globalconfig_dropped_from_the_list_and_tightened_in_the_same_change_is_SYG0106Async()
    {
        using GitFixture fixture = await GitFixture.CreateAsync("master", withOrigin: true, Token);
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", Settings, "chore: settings", Token);
        _ = await fixture.CommitFileAsync("catalog/rules.json", BaseCatalog, "chore: catalog", Token);
        _ = await fixture.CommitFileAsync("policy.globalconfig", "dotnet_diagnostic.CA1.severity = none\n", "chore: policy", Token);
        _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "master");
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
        _ = await fixture.CommitFileAsync("policy.globalconfig", "# nothing exempt\n", "fix: lift the exemption", Token);
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", """{ "schemaVersion": 1 }""", "fix: drop the list", Token);

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: lift the exemption");

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Contains("drops the none setting of CA1", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_head_catalog_blob_git_cannot_read_is_the_problem_of_the_settings_read_and_exits_2Async()
    {
        // The settings of the head commit are read through the gate's own object reads (issue #975): the tree is listed with
        // the sizes of its blobs, so a blob git cannot read fails the listing - and the run ends with the problem of the
        // settings, before a rule runs.
        using GitFixture fixture = await RuleAddedAsync();
        string blob = (await fixture.GitAsync(Token, "rev-parse", "HEAD:catalog/rules.json")).Trim();
        string loose = Path.Combine(fixture.WorkDirectory, ".git", "objects", blob[..2], blob[2..]);
        Assert.True(File.Exists(loose), "the blob of the head catalog is a loose object: " + loose);
        File.Delete(loose);

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: add a rule");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-SETTINGS", sarif.ProblemIds, StringComparer.Ordinal);
        Assert.Empty(sarif.RuleIds);
        Assert.Contains("the settings of the head commit could not be read", sarif.Text, StringComparison.Ordinal);
        Assert.Contains("git ls-tree -r -l -z --full-tree", sarif.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_base_catalog_blob_git_cannot_read_is_SYG_GIT_from_SYG0106_and_exits_2Async()
    {
        // The change touches the settings file, so the rule reads the settings of the base - and the base's tree is listed
        // with the sizes of its blobs: a blob git cannot read there fails that listing, and the failure is the SYG-GIT problem
        // of SYG0106, as it was when the view of the base read it itself.
        using GitFixture fixture = await RuleAddedAsync();
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", Settings, "fix: touch the settings", Token);
        string blob = (await fixture.GitAsync(Token, "rev-parse", "origin/master:catalog/rules.json")).Trim();
        string loose = Path.Combine(fixture.WorkDirectory, ".git", "objects", blob[..2], blob[2..]);
        Assert.True(File.Exists(loose), "the blob of the base catalog is a loose object: " + loose);
        File.Delete(loose);

        (GitRun run, SarifFile sarif) = await CheckAsync(fixture, "fix: add a rule");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SYG-GIT", sarif.ProblemIds, StringComparer.Ordinal);
        Assert.Empty(sarif.RuleIds);
        Assert.Contains("SYG0106 could not read the repository", sarif.Text, StringComparison.Ordinal);
    }
}
