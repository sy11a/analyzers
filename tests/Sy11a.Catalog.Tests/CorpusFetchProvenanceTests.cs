using Sy11a.Catalog.Cli;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The corpus fetch takes its host and its commit from the corpus file alone (#913), through a real https fetch from
/// <see cref="HttpsGitServer"/> (#933). Each row clones a corpus clone that holds only the initial commit, points its
/// <c>origin</c> at the corpus host, plants one redirect of its own config (or of the environment), and resolves an entry
/// pinned to the corpus host's URL and its pushed commit. Whatever the clone says, the recorded commit is the pinned one,
/// fetched from the pinned host: the server never sees a request for <c>evil.git</c>, and nothing is written into the
/// clone. A commit the host does not have, a pin that names a tree, and an entry with no pin are refused. Each row gets its
/// own <c>TMPDIR</c> (the fetch's own repository lands there) and the fixture's <c>HOME</c> (its <c>.gitconfig</c> trusts the
/// test CA), with no <c>XDG_CONFIG_HOME</c>; they are process wide and are put back, with the <c>GIT_CONFIG_*</c> words a
/// row sets. Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[Trait("Category", "EndToEnd")]
public sealed class CorpusFetchProvenanceTests : IClassFixture<CorpusFetchProvenanceFixture>, IDisposable
{
    private const string FetchRepositoryPattern = "sy11a-catalog-fetch-*";

    private static readonly string[] _savedNames = ["HOME", "XDG_CONFIG_HOME", "TMPDIR", "GIT_CONFIG_COUNT", "GIT_CONFIG_KEY_0", "GIT_CONFIG_VALUE_0"];

    private readonly CorpusFetchProvenanceFixture _fixture;

    private readonly Dictionary<string, string?> _saved;

    private readonly TempDirectory _temp = new();

    private readonly int _requestsBefore;

    public CorpusFetchProvenanceTests(CorpusFetchProvenanceFixture fixture)
    {
        _fixture = fixture;
        _saved = _savedNames.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name), StringComparer.Ordinal);
        Environment.SetEnvironmentVariable("HOME", fixture.Home);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", value: null);
        Environment.SetEnvironmentVariable("TMPDIR", Directory.CreateDirectory(_temp.Combine("tmp")).FullName);
        _requestsBefore = fixture.Server.RequestedPaths.Count;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (KeyValuePair<string, string?> saved in _saved)
        {
            Environment.SetEnvironmentVariable(saved.Key, saved.Value);
        }

        _temp.Dispose();
    }

    private IReadOnlyList<string> RequestsOfThisRow => [.. _fixture.Server.RequestedPaths.Skip(_requestsBefore)];

    private string[] FetchRepositories => Directory.GetDirectories(_temp.Combine("tmp"), FetchRepositoryPattern);

    // A corpus clone holding the initial commit alone, its origin the corpus host's https URL.
    private async Task<string> CloneAsync(string name, string? origin = null)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hostile clone config plants shell commands");
        string clone = _temp.Combine(name);
        _ = await HostileRepository.SetUpAsync(_temp.Path, Token, "clone", "--quiet", _fixture.SeedRepository, clone);
        _ = await HostileRepository.SetUpAsync(clone, Token, "remote", "set-url", "origin", origin ?? _fixture.GoodUrl);
        return clone;
    }

    // The corpus entry of the clone at origin/main with the URL and the commit given.
    private static CorpusRepositoryEntry EntryOf(string clone, string? url, string? commit)
        => CorpusEntryJson.Entry(clone, "origin/main", url, commit);

    // The entry pinned to the commit pushed to the corpus host.
    private CorpusRepositoryEntry PinnedEntryOf(string clone) => EntryOf(clone, _fixture.GoodUrl, _fixture.Pushed);

    private async Task AssertThePinnedCommitCameFromTheCorpusHostAsync(RevisionResult result, string clone)
    {
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(_fixture.Pushed, result.Sha);
        Assert.NotEmpty(RequestsOfThisRow);
        Assert.All(RequestsOfThisRow, path => Assert.StartsWith("/good.git/", path, StringComparison.Ordinal));
        Assert.False(await HostileRepository.HasObjectAsync(clone, _fixture.Pushed, Token), "the fetch wrote into the corpus clone");
        string fetched = Assert.Single(FetchRepositories);
        Assert.True(await HostileRepository.HasObjectAsync(fetched, _fixture.Pushed, Token), "the fetch's own repository lacks the pinned commit");
    }

    // Resolves the entry and asserts it is refused with the failure status given: no commit is recorded and no fetch
    // repository is left behind.
    private async Task<RevisionResult> ResolveRefusedAsync(CorpusRepositoryEntry entry, string failureStatus)
    {
        RevisionResult result = await CorpusRevision.ResolveAsync(entry, noFetch: false, Token);
        Assert.Equal(failureStatus, result.FailureStatus);
        Assert.Null(result.Sha);
        Assert.Empty(FetchRepositories);
        return result;
    }

    // A home of the row's own as HOME: its global config (at the path given, under the home) trusts the test CA and holds the
    // extra text.
    private void UseHome(string name, string configPath, string extra)
    {
        _ = _temp.WriteFile(Path.Combine(name, configPath), _fixture.CaConfig + "\n" + extra);
        Environment.SetEnvironmentVariable("HOME", _temp.Combine(name));
    }

    // #1446: the fetch reads the global config in $HOME alone. A config under an XDG_CONFIG_HOME outside $HOME is a word the
    // sandboxed code could have written: its CA does not reach the fetch, which then fails, and never passes.
    [Fact]
    public async Task A_global_config_under_an_XDG_CONFIG_HOME_outside_HOME_does_not_reach_the_fetchAsync()
    {
        string clone = await CloneAsync("xdg-outside-home");
        _ = _temp.WriteFile(Path.Combine("xdg", "git", "config"), _fixture.CaConfig + "\n");
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _temp.Combine("xdg"));
        Environment.SetEnvironmentVariable("HOME", Directory.CreateDirectory(_temp.Combine("empty-home")).FullName);

        RevisionResult result = await ResolveRefusedAsync(PinnedEntryOf(clone), "fetch-failed");

        Assert.StartsWith("git fetch exit code", result.Error, StringComparison.Ordinal);
    }

    // A config file that rewrites the corpus host's URL to evil.git.
    private string WriteRewriteFile()
        => _temp.WriteFile("rewrite.cfg", "[url \"" + _fixture.EvilUrl + "\"]\n\tinsteadOf = " + _fixture.GoodUrl + "\n");

    [Fact]
    public async Task A_pinned_fetch_records_the_pinned_commit_from_the_corpus_host_and_writes_nothing_into_the_cloneAsync()
    {
        string clone = await CloneAsync("plain");

        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);

        await AssertThePinnedCommitCameFromTheCorpusHostAsync(result, clone);
    }

    [Fact]
    public async Task A_clone_whose_remote_url_points_elsewhere_cannot_swap_the_corpusAsync()
    {
        string clone = await CloneAsync("remote-url", origin: _fixture.EvilUrl);

        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);

        await AssertThePinnedCommitCameFromTheCorpusHostAsync(result, clone);
    }

    [Fact]
    public async Task A_clone_whose_config_rewrites_the_corpus_url_with_insteadOf_cannot_swap_the_corpusAsync()
    {
        string clone = await CloneAsync("instead-of");
        _ = await HostileRepository.SetUpAsync(clone, Token, "config", "url." + _fixture.EvilUrl + ".insteadOf", _fixture.GoodUrl);

        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);

        await AssertThePinnedCommitCameFromTheCorpusHostAsync(result, clone);
    }

    [Fact]
    public async Task A_clone_whose_pushurl_points_elsewhere_cannot_swap_the_corpusAsync()
    {
        string clone = await CloneAsync("pushurl");
        _ = await HostileRepository.SetUpAsync(clone, Token, "config", "remote.origin.pushurl", _fixture.EvilUrl);

        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);

        await AssertThePinnedCommitCameFromTheCorpusHostAsync(result, clone);
    }

    [Fact]
    public async Task A_clone_whose_config_includes_a_rewrite_file_cannot_swap_the_corpusAsync()
    {
        string clone = await CloneAsync("include");
        _ = await HostileRepository.SetUpAsync(clone, Token, "config", "include.path", WriteRewriteFile());

        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);

        await AssertThePinnedCommitCameFromTheCorpusHostAsync(result, clone);
    }

    [Fact]
    public async Task A_clone_whose_config_includes_a_rewrite_file_by_includeIf_cannot_swap_the_corpusAsync()
    {
        string clone = await CloneAsync("include-if");
        _ = await HostileRepository.SetUpAsync(clone, Token, "config", "includeIf.gitdir:" + clone + "/.path", WriteRewriteFile());

        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);

        await AssertThePinnedCommitCameFromTheCorpusHostAsync(result, clone);
    }

    [Fact]
    public async Task A_rewrite_injected_through_GIT_CONFIG_words_of_the_environment_cannot_swap_the_corpusAsync()
    {
        string clone = await CloneAsync("config-env");
        Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", "1");
        Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", "url." + _fixture.EvilUrl + ".insteadOf");
        Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", _fixture.GoodUrl);

        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);

        await AssertThePinnedCommitCameFromTheCorpusHostAsync(result, clone);
    }

    [Fact]
    public async Task A_credential_helper_of_the_clone_never_runs_when_the_corpus_host_asks_for_credentialsAsync()
    {
        string authUrl = _fixture.Server.UrlOf("auth/good.git");
        string clone = await CloneAsync("credential", origin: authUrl);
        (string script, string marker) = await HostileRepository.MarkerScriptAsync(_temp.Path, "credential-helper", Token);
        _ = await HostileRepository.SetUpAsync(clone, Token, "config", "credential.helper", "!" + script);

        RevisionResult result = await CorpusRevision.ResolveAsync(EntryOf(clone, authUrl, _fixture.Pushed), noFetch: false, Token);

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Contains("/auth/good.git/info/refs", RequestsOfThisRow, StringComparer.Ordinal);
        Assert.False(File.Exists(marker), "the clone's credential helper ran");
        Assert.Empty(FetchRepositories);
    }

    [Fact]
    public async Task A_pinned_commit_the_corpus_host_does_not_have_is_refusedAsync()
    {
        string clone = await CloneAsync("wrong-commit");

        RevisionResult result = await CorpusRevision.ResolveAsync(EntryOf(clone, _fixture.GoodUrl, _fixture.Evil), noFetch: false, Token);

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Null(result.Sha);
        Assert.StartsWith("git fetch exit code", result.Error, StringComparison.Ordinal);
        Assert.Contains("not our ref", result.Error, StringComparison.Ordinal);
        Assert.All(RequestsOfThisRow, path => Assert.StartsWith("/good.git/", path, StringComparison.Ordinal));
        Assert.Empty(FetchRepositories);
    }

    [Fact]
    public async Task A_pin_that_names_a_tree_not_a_commit_is_refusedAsync()
    {
        string clone = await CloneAsync("tree-pin");

        RevisionResult result = await CorpusRevision.ResolveAsync(EntryOf(clone, _fixture.GoodUrl, _fixture.PushedTree), noFetch: false, Token);

        Assert.Equal("ref-not-found", result.FailureStatus);
        Assert.Null(result.Sha);
        Assert.Contains("is not a commit", result.Error, StringComparison.Ordinal);
        Assert.Empty(FetchRepositories);
    }

    [Theory]
    [InlineData("file")]
    [InlineData("http")]
    public async Task A_global_insteadOf_that_rewrites_the_corpus_url_to_a_scheme_other_than_https_is_refusedAsync(string scheme)
    {
        string clone = await CloneAsync("global-instead-of-" + scheme);
        string target = scheme is "file" ? "file://" + _fixture.SeedRepository : "http://127.0.0.1:1/good.git";
        UseHome("home-" + scheme, ".gitconfig", "[url \"" + target + "\"]\n\tinsteadOf = " + _fixture.GoodUrl + "\n");

        RevisionResult result = await ResolveRefusedAsync(PinnedEntryOf(clone), "fetch-failed");

        Assert.Contains("not allowed", result.Error, StringComparison.Ordinal);
        Assert.Empty(RequestsOfThisRow);
    }

    [Fact]
    public async Task A_fetched_repository_is_archived_by_GIT_DIR_under_safe_bareRepository_explicitAsync()
    {
        string clone = await CloneAsync("bare-explicit");
        UseHome("home-explicit", Path.Combine(".config", "git", "config"), "[safe]\n\tbareRepository = explicit\n");
        RevisionResult result = await CorpusRevision.ResolveAsync(PinnedEntryOf(clone), noFetch: false, Token);
        Assert.True(result.IsSuccess, result.Error);
        string fetched = Assert.Single(FetchRepositories);
        string copyRoot = Directory.CreateDirectory(_temp.Combine("copy")).FullName;

        int exitCode = await RepositoryExtractor.ExtractRepoAsync(
            new CorpusRepositoryEntry(Name: "corpus", Path: fetched), _fixture.Pushed, copyRoot, fetched, Token);

        Assert.Equal(0, exitCode);
        Assert.Equal("pushed\n", await File.ReadAllTextAsync(Path.Combine(copyRoot, "c.txt"), Token));
    }

    [Fact]
    public async Task An_entry_without_url_and_commit_is_refused_and_reaches_no_hostAsync()
    {
        string clone = await CloneAsync("unpinned");

        RevisionResult result = await CorpusRevision.ResolveAsync(EntryOf(clone, url: null, commit: null), noFetch: false, Token);

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Contains("names no \"url\" and \"commit\"", result.Error, StringComparison.Ordinal);
        Assert.Empty(RequestsOfThisRow);
        Assert.False(await HostileRepository.HasObjectAsync(clone, _fixture.Pushed, Token), "the clone was fetched into");
        Assert.Empty(FetchRepositories);
    }
}
