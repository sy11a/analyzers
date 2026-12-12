using System.Text.Json;

namespace Sy11a.Catalog.Tests;

[Trait("Category", "EndToEnd")]
public sealed class AuditRefEndToEndTests(AuditRefFixture fixture) : IClassFixture<AuditRefFixture>
{
    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private static JsonElement Repository(JsonDocument audit, string name) =>
        audit.RootElement.GetProperty("repositories").EnumerateArray().Single(r => Text(r, "name") == name);

    [Fact]
    public void Fetch_records_the_pushed_commit_through_a_real_https_fetch_from_the_corpus_host()
    {
        JsonElement cloned = Repository(fixture.FetchRun, "cloned");

        Assert.NotEqual(fixture.InitialSha, fixture.PushedSha, StringComparer.Ordinal);
        Assert.Equal("origin/HEAD", Text(cloned, "ref"));
        Assert.Equal("ok", Text(cloned, "status"));
        Assert.Equal(fixture.PushedSha, Text(cloned, "sha"));
        Assert.Contains("/bare.git/info/refs", fixture.RequestedPaths, StringComparer.Ordinal);
        Assert.All(fixture.RequestedPaths, path => Assert.StartsWith("/bare.git/", path, StringComparison.Ordinal));
    }

    [Fact]
    public void Fetch_leaves_the_corpus_clone_and_the_temp_directory_as_they_were()
    {
        Assert.Equal(fixture.InitialSha, fixture.OriginHeadAfterFetch, StringComparer.Ordinal);
        Assert.False(fixture.CloneHoldsPushedAfterFetch, "the fetch wrote into the corpus clone");
        Assert.Empty(fixture.FetchRepositoriesLeft);
    }

    [Fact]
    public void Fetch_of_an_entry_without_url_and_commit_is_refused()
    {
        JsonElement unpinned = Repository(fixture.FetchRun, "unpinned");

        Assert.Equal("fetch-failed", Text(unpinned, "status"));
        Assert.Equal(string.Empty, Text(unpinned, "sha"));
        string error = Assert.Single(unpinned.GetProperty("errors").EnumerateArray()).GetString()!;
        Assert.Contains("names no \"url\" and \"commit\"", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Fetch_of_a_pinned_commit_the_corpus_host_does_not_have_is_refused()
    {
        JsonElement wrong = Repository(fixture.FetchRun, "wrongcommit");

        Assert.Equal("fetch-failed", Text(wrong, "status"));
        Assert.Equal(string.Empty, Text(wrong, "sha"));
        string error = Assert.Single(wrong.GetProperty("errors").EnumerateArray()).GetString()!;
        Assert.StartsWith("git fetch exit code", error, StringComparison.Ordinal);
        Assert.Contains("not our ref", error, StringComparison.Ordinal);
    }

    [Fact]
    public void No_fetch_records_the_commit_fetched_by_the_fixture_outside_the_gate()
    {
        JsonElement cloned = Repository(fixture.NoFetchAfterManualFetchRun, "cloned");

        Assert.NotEqual(fixture.InitialSha, fixture.PushedSha, StringComparer.Ordinal);
        Assert.Equal(fixture.PushedSha, Text(cloned, "sha"));
        Assert.Equal("ok", Text(cloned, "status"));
    }

    [Fact]
    public void No_fetch_records_the_commit_the_clone_already_had()
    {
        JsonElement cloned = Repository(fixture.NoFetchRun, "cloned");

        Assert.Equal(fixture.InitialSha, Text(cloned, "sha"));
        Assert.Equal("ok", Text(cloned, "status"));
    }

    [Fact]
    public void Unknown_ref_is_ref_not_found_with_empty_sha_and_the_audit_goes_on()
    {
        JsonElement missing = Repository(fixture.AllRun, "norref");

        Assert.Equal("ref-not-found", Text(missing, "status"));
        Assert.Equal("no-such-ref", Text(missing, "ref"));
        Assert.Equal(string.Empty, Text(missing, "sha"));
        Assert.Equal("ok", Text(Repository(fixture.AllRun, "basic"), "status"));
        Assert.Equal("ok", Text(Repository(fixture.AllRun, "cloned"), "status"));
        Assert.Equal(fixture.InitialSha, Text(Repository(fixture.AllRun, "cloned"), "sha"));
    }

    [Fact]
    public void Unreachable_corpus_host_is_fetch_failed_with_the_git_exit_code()
    {
        JsonElement dead = Repository(fixture.FetchRun, "deadremote");

        Assert.Equal("fetch-failed", Text(dead, "status"));
        Assert.Equal(string.Empty, Text(dead, "sha"));
        string error = Assert.Single(dead.GetProperty("errors").EnumerateArray()).GetString()!;
        Assert.StartsWith("git fetch exit code", error, StringComparison.Ordinal);
    }

    [Fact]
    public void At_records_the_commit_of_the_earlier_result_not_the_new_head()
    {
        JsonElement basic = Repository(fixture.AtRun, "basic");

        Assert.NotEqual(fixture.BasicOldSha, fixture.BasicNewSha, StringComparer.Ordinal);
        Assert.Equal(fixture.BasicOldSha, Text(Repository(fixture.AllRun, "basic"), "sha"));
        Assert.Equal(fixture.BasicOldSha, Text(basic, "sha"));
        Assert.Equal("ok", Text(basic, "status"));
    }
}
