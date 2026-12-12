using static Sy11a.Opsec.SmallTests.SyntheticShapes;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The <c>opsec</c> settings through the tool (case 0013 R-030 to R-032): read from the index in both modes, every entry
/// printed in the header with its rules and reason, an entry that exempted nothing saying so, SYO0001 still run on every
/// file, and a settings file with a problem ending the run with SY-SETTINGS.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CheckSettingsCliTests
{
    private const string SettingsFile = "sy11a-analyzers.json";

    private const string Entries = """
        {
          "schemaVersion": 1,
          "opsec": {
            "allowPaths": [
              { "path": "fixtures/**", "rules": ["SYO0002", "SYO0003"], "reason": "synthetic shapes" },
              { "path": "docs/*.md", "rules": ["SYO0003"], "reason": "documentation ranges" }
            ]
          }
        }
        """;

    [Theory]
    [InlineData("--full")]
    [InlineData("--staged")]
    public async Task Every_entry_is_listed_in_the_header_and_SYO0001_still_runs_on_the_exempted_pathsAsync(string mode)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.StageAsync(SettingsFile, Entries);
        await fixture.StageAsync("fixtures/token.txt", "a zzqvendor fixture\n");

        OpsecResult result = await fixture.CheckAsync(1, "check", mode);

        Assert.Equal("fixtures/token.txt", result.SingleHit().Uri);
        result.AssertHeader(
            "allowPaths:",
            "- `fixtures/**` (SYO0002, SYO0003): synthetic shapes",
            "    exempts nothing",
            "- `docs/*.md` (SYO0003): documentation ranges");
        Assert.Contains("documentation ranges" + Environment.NewLine + "    exempts nothing", result.Run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_header_entry_whose_glob_or_reason_holds_a_fragment_is_maskedAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.StageAsync(
            SettingsFile,
            """{"schemaVersion":1,"opsec":{"allowPaths":[{"path":"zzqvendor/**","rules":["SYO0002"],"reason":"tokens of ZZQVendor"}]}}""");

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        result.AssertHeader("- `***/**` (SYO0002): tokens of \\*\\*\\*");
        Assert.DoesNotContain("zzqvendor", result.Run.Output, StringComparison.OrdinalIgnoreCase);
        // The settings file itself holds the fragment: it is scanned like every other blob.
        Assert.Equal(SettingsFile, result.SingleHit().Uri);
    }

    [Theory]
    // A tracked file without entries.
    [InlineData(true, """{"schemaVersion":1,"opsec":{"allowPaths":[]}}""")]
    // An untracked file, even one the gate would refuse: the index has no settings file.
    [InlineData(false, """{"schemaVersion":1,"opsec":{"allowPaths":[{"path":"a/**","rules":["SYO0001"],"reason":"untracked"}]}}""")]
    public async Task A_run_whose_index_gives_no_entry_prints_no_allowPaths_blockAsync(bool tracked, string settings)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        fixture.Write(SettingsFile, settings);
        if (tracked)
        {
            await fixture.GitAsync("add", "--", SettingsFile);
        }

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertClean();
        Assert.DoesNotContain("allowPaths:", result.Run.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"path":"a/**","rules":["SYO0001"],"reason":"never"}""", "can never be allowlisted (decision 0015)")]
    [InlineData("""{"path":"a/**","rules":["SYO0042"],"reason":"typo"}""", "which is no rule of the opsec gate")]
    [InlineData("""{"path":"a/**","rules":[],"reason":"none"}""", "is empty")]
    [InlineData("""{"path":"a/**","rules":["SYO0002"],"reason":" "}""", "must not be empty")]
    [InlineData("""{"path":"/a/**","rules":["SYO0002"],"reason":"rooted"}""", "does not parse as a glob")]
    [InlineData("""{"path":"a/**","rules":["SYO0002"],"reason":"r","expires":"never"}""", "is unknown")]
    [InlineData("""{"path":["a/**"],"rules":["SYO0002"],"reason":"r"}""", "must be a string")]
    public async Task A_settings_entry_with_a_problem_exits_2_with_SY_SETTINGSAsync(string entry, string reason)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.StageAsync(SettingsFile, "{\"schemaVersion\":1,\"opsec\":{\"allowPaths\":[" + entry + "]}}");
        await fixture.StageAsync("a.txt", "zzqvendor\n");

        OpsecResult result = await fixture.CheckAsync(2, "check", "--full");

        result.AssertRefused("SY-SETTINGS", reason);
    }

    [Fact]
    public async Task The_settings_are_read_from_the_index_not_from_the_working_treeAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.StageAsync(SettingsFile, """{"schemaVersion":1,"opsec":{"allowPaths":[{"path":"a/**","rules":["SYO0002"],"reason":"staged"}]}}""");
        // The working-tree copy is broken after the stage: the index copy is what the gate reads.
        fixture.Write(SettingsFile, """{"schemaVersion":1,"opsec":{"allowPaths":[{"path":"a/**","rules":["SYO0001"],"reason":"edited"}]}}""");

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertHeader("- `a/**` (SYO0002): staged");
    }

    public static TheoryData<string, string> EntriesThatQuoteAShape()
    {
        string token = Token("ghp_", 'Q', 36);
        return new()
        {
            // An unknown key of an entry: the message names the key.
            { "{\"path\":\"a/**\",\"rules\":[\"SYO0002\"],\"reason\":\"r\",\"" + token + "\":1}", "is unknown" },
            { "{\"path\":\"a/**\",\"rules\":[\"SYO0002\"],\"reason\":\"r\",\"" + PublicEmail + "\":1}", "is unknown" },
            // A rule id that is no rule of the gate: the message names the id.
            { "{\"path\":\"a/**\",\"rules\":[\"" + token + "\"],\"reason\":\"r\"}", "which is no rule of the opsec gate" },
            { "{\"path\":\"a/**\",\"rules\":[\"" + PublicEmail + "\"],\"reason\":\"r\"}", "which is no rule of the opsec gate" },
        };
    }

    [Theory]
    // m2 of the review of #1300/#1305: the shapes are registered with the mask right after the list loads, so a settings
    // refusal that quotes the file's own words never shows a secret or an email shape in them.
    [MemberData(nameof(EntriesThatQuoteAShape))]
    public async Task A_settings_refusal_that_quotes_a_shape_masks_itAsync(string entry, string reason)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.StageAsync(SettingsFile, "{\"schemaVersion\":1,\"opsec\":{\"allowPaths\":[" + entry + "]}}");

        // A child process: the mask's registered shapes are process wide, and an earlier in-process run would have left
        // them registered for this one.
        OpsecRun run = await OpsecTool.RunChildAsync(fixture.Repository, fixture.ListPath, "check", "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        OpsecResult result = new(run, fixture.DefaultSarif);
        result.AssertRefused("SY-SETTINGS", reason);
        string sarif = await File.ReadAllTextAsync(fixture.DefaultSarif, TestContext.Current.CancellationToken);
        foreach (string text in new[] { result.Run.Output, result.Run.Error, sarif })
        {
            Assert.DoesNotContain("QQQQ", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("zzqcorp", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
