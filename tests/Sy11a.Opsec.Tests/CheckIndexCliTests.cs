namespace Sy11a.Opsec.Tests;

/// <summary>
/// The index as the run reads it, at its edges (case 0013 R-003, R-030): an entry whose blob the store lost fails the run
/// with SYO-GIT, a settings path that is no regular file or cannot be read is SY-SETTINGS, an unmerged path is read at its
/// highest stage - the settings file and the scanned blob alike.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CheckIndexCliTests
{
    private const string SettingsFile = "sy11a-analyzers.json";

    // An object id the fixture's store does not hold.
    private const string Lost = "1234567812345678123456781234567812345678";

    private static string Settings(string reason)
        => "{\"schemaVersion\":1,\"opsec\":{\"allowPaths\":[{\"path\":\"a/**\",\"rules\":[\"SYO0002\"],\"reason\":\"" + reason + "\"}]}}";

    [Fact]
    public async Task An_index_entry_whose_blob_the_store_lost_exits_2_with_SYO_GITAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.GitAsync("update-index", "--add", "--info-only", "--cacheinfo", "100644," + Lost + ",docs/zzqvendor-ghost.txt");

        OpsecResult result = await fixture.CheckAsync(2, "check", "--full");

        result.AssertRefused("SYO-GIT", "the object store holds no object " + Lost);
        Assert.DoesNotContain("zzqvendor", result.Run.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("link", "is a symbolic link; the gate reads only a regular file of the repository")]
    [InlineData("gitlink", "is not a regular file of the repository")]
    [InlineData("lost blob", "the object store holds no object " + Lost)]
    [InlineData("utf-16", "the settings of the index could not be read: The settings file 'sy11a-analyzers.json' is not UTF-8 (its first bytes are a UTF-16 BOM)")]
    public async Task A_settings_path_the_gate_cannot_read_as_a_regular_file_exits_2_with_SY_SETTINGSAsync(string shape, string reason)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        switch (shape)
        {
            case "link":
                {
                    _ = File.CreateSymbolicLink(fixture.FullPath(SettingsFile), "README.md");
                    await fixture.GitAsync("add", "--", SettingsFile);
                    break;
                }

            case "gitlink":
                {
                    await fixture.GitAsync("update-index", "--add", "--cacheinfo", "160000," + Lost + "," + SettingsFile);
                    break;
                }

            case "lost blob":
                {
                    await fixture.GitAsync("update-index", "--add", "--info-only", "--cacheinfo", "100644," + Lost + "," + SettingsFile);
                    break;
                }

            default:
                {
                    fixture.WriteBytes(SettingsFile, [0xFF, 0xFE, 0x7B, 0x00, 0x7D, 0x00]);
                    await fixture.GitAsync("add", "--", SettingsFile);
                    break;
                }
        }

        OpsecResult result = await fixture.CheckAsync(2, "check", "--full");

        result.AssertRefused("SY-SETTINGS", reason);
    }

    [Fact]
    public async Task An_unmerged_path_is_read_at_its_highest_stage_for_the_settings_and_the_scanAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor");
        await fixture.CommitAsync((SettingsFile, Settings("base")), ("a.txt", "base line\n"));
        await fixture.GitAsync("switch", "--quiet", "-c", "theirs");
        await fixture.CommitAsync((SettingsFile, Settings("theirs")), ("a.txt", "their zzqvendor line\n"));
        await fixture.GitAsync("switch", "--quiet", "-");
        await fixture.CommitAsync((SettingsFile, Settings("ours")), ("a.txt", "our clean line\n"));
        (int mergeExit, _, _) = await RealGit.TryRunAsync(fixture.Repository, environment: null, TestContext.Current.CancellationToken, "merge", "--quiet", "theirs");
        Assert.NotEqual(0, mergeExit);

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        // Stage 3 (theirs) is the one read: its settings reason is in the header and its line is the finding.
        result.AssertHeader("- `a/**` (SYO0002): theirs");
        Assert.Equal(("a.txt", 1, 7, "protected identifier (list entry 1)"), result.SingleHit());
    }
}
