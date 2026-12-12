using System.Text.Json;
using Sy11a.Lint.Tests;

namespace Sy11a.Git.Tests;

/// <summary>
/// SYG0107 as a process (0010 R-060): a real merge of the base into the branch in a squash-only repository is exit 1, and the
/// rule-kinds file holds one blocking quality row for each rule of slices 4.1 and 4.3 and of SYG0114 and SYG0115, and a
/// warning quality row for SYG0116.
/// </summary>
public sealed class SquashOnlyCliTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<GitFixture> SquashOnlyBranchAsync(bool squashOnly)
    {
        GitFixture fixture = await GitFixture.FeatureBranchAsync(Token);
        string flag = squashOnly ? "true" : "false";
        _ = await fixture.CommitFileAsync("sy11a-analyzers.json", "{ \"schemaVersion\": 1, \"git\": { \"squashOnly\": " + flag + " } }\n", "chore: settings", Token);
        _ = await fixture.CommitFileAsync("src/a.txt", "a\n", "feat: add a", Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "master");
        _ = await fixture.CommitFileAsync("other.txt", "o\n", "chore: other", Token);
        _ = await fixture.GitAsync(Token, "switch", "--quiet", "feature/x");
        _ = await fixture.GitAsync(Token, "merge", "--quiet", "--no-ff", "-m", "Merge branch 'master' into feature/x", "master");
        return fixture;
    }

    [Fact]
    public async Task A_merge_of_the_base_into_the_branch_is_SYG0107_and_exit_1Async()
    {
        using GitFixture fixture = await SquashOnlyBranchAsync(squashOnly: true);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal("SYG0107", SarifFile.Read(fixture.DefaultSarif).FirstResult.RuleId);
        Assert.Contains("is a merge commit", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_merge_with_squash_only_false_is_exit_0Async()
    {
        using GitFixture fixture = await SquashOnlyBranchAsync(squashOnly: false);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, environment: null, Token, "check");

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(0, SarifFile.Read(fixture.DefaultSarif).ResultCount);
    }

    [Fact]
    public void Each_blocking_rule_of_slices_4_1_and_4_3_has_one_quality_row_in_the_rule_kinds_file()
    {
        string path = Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "policy", "rule-kinds.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        List<JsonElement> rows = [.. document.RootElement.EnumerateArray()];
        string[] ids = [.. rows.Select(static row => row.GetProperty("id").GetString()!)];

        foreach (string id in new[] { "SYG0107", "SYG0110", "SYG0111", "SYG0113", "SYG0114", "SYG0115" })
        {
            JsonElement row = Assert.Single(rows, row => row.GetProperty("id").GetString() == id);
            Assert.Equal("quality", row.GetProperty("kind").GetString());
            Assert.Equal("block", row.GetProperty("effect").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("variant").ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("reason").GetString()));
        }

        // SYG0116 is a warning (C-13): its row is a quality row that warns and never blocks.
        JsonElement editor = Assert.Single(rows, static row => row.GetProperty("id").GetString() is "SYG0116");
        Assert.Equal("quality", editor.GetProperty("kind").GetString());
        Assert.Equal("warn", editor.GetProperty("effect").GetString());
        Assert.Equal(JsonValueKind.Null, editor.GetProperty("variant").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(editor.GetProperty("reason").GetString()));

        Assert.Equal<string>(ids.Order(StringComparer.Ordinal), ids, StringComparer.Ordinal);
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }
}
