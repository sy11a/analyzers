using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// What the corpus fetch, the one git that fetches on purpose (#893), starts: seen through a stand-in <c>git</c> outside the
/// repository that records its arguments and its environment. The fetch carries the shared <c>-c</c> list (no fsmonitor, no
/// hooks, no signature verifier, short submodule diffs, no credential helper or askpass, no alternate-refs command, no
/// auto maintenance) but not <c>protocol.allow=never</c>, and <c>--no-recurse-submodules</c>; it allows https alone and
/// sets an empty <c>GIT_ASKPASS</c>, so no program is looked up on the <c>PATH</c>. The rev-parse after it runs with <c>protocol.allow=never</c> and no protocol at all.
/// The fetch is pinned (#913): it runs in a fresh repository of its own (<c>-C</c> and <c>GIT_DIR</c> name it, never the
/// corpus clone), with the system config off, and names the corpus file's URL and commit alone, by protocol version 2.
/// The <c>PATH</c> is process wide and is put back. Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CorpusFetchStartTests : IDisposable
{
    private readonly StandInGit _standIn = new("XDG_CONFIG_HOME");

    private readonly TempDirectory _temp = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _standIn.Dispose();
        _temp.Dispose();
    }

    private const string Url = "https://corpus.example.invalid/repo.git";

    private static readonly string _commit = new('c', 40);

    private string Clone => _temp.Combine("repo");

    private sealed record RecordedCall(IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment);

    private async Task<(IReadOnlyList<RecordedCall> Calls, string Git)> ResolveThroughStandInAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a shell script");
        string repository = _temp.Combine("repo");
        _ = Directory.CreateDirectory(Path.Combine(repository, ".git"));
        string bin = Directory.CreateDirectory(_temp.Combine("bin")).FullName;
        string log = _temp.Combine("calls.log");
        string git = await _standIn.InstallAsync(
            bin,
            "#!/bin/sh\n{ echo '@@call'; for a in \"$@\"; do printf 'ARG=%s\\n' \"$a\"; done; /usr/bin/env | sed 's/^/ENV=/'; } >> '" + log + "'\nexit 0\n",
            Token);

        // The stand-in sits in a user-owned directory, which the ownership check of git (#1042) refuses: the seam answers it
        // as root-owned, so these rows keep pinning what the fetch is started with, and nothing else.
        OwnershipReadSeam.SetRootOwned();
        _ = await CorpusRevision.ResolveAsync(CorpusEntryJson.Entry(repository, "HEAD", Url, _commit), noFetch: false, Token);

        List<RecordedCall> calls = [];
        foreach (string block in (await File.ReadAllTextAsync(log, Token)).Split("@@call\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string[] lines = block.Split('\n');
            calls.Add(new RecordedCall(
                [.. lines.Where(line => line.StartsWith("ARG=", StringComparison.Ordinal)).Select(line => line[4..])],
                lines.Where(line => line.StartsWith("ENV=", StringComparison.Ordinal) && line.Contains('=', StringComparison.Ordinal))
                    .Select(line => line[4..])
                    .Where(line => line.Contains('=', StringComparison.Ordinal))
                    .GroupBy(line => line[..line.IndexOf('=', StringComparison.Ordinal)], StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.Last()[(group.Key.Length + 1)..], StringComparer.Ordinal)));
        }

        return (calls, git);
    }

    // The -c settings of a call, in order: each value that follows a "-c" before the subcommand.
    private static List<string> Settings(RecordedCall call)
    {
        List<string> settings = [];
        for (int i = 0; i + 1 < call.Arguments.Count && call.Arguments[i] is "-c"; i += 2)
        {
            settings.Add(call.Arguments[i + 1]);
        }

        return settings;
    }

    private static string[] SharedSettings(string git)
    {
        return
        [
            "core.fsmonitor=false",
            "core.hooksPath=" + git,
            "log.showSignature=false",
            "gpg.program=",
            "gpg.ssh.program=",
            "gpg.x509.program=",
            "diff.submodule=short",
            "credential.helper=",
            "core.alternateRefsCommand=exit 0 #",
            "maintenance.auto=false",
            "gc.auto=0",
            "core.askPass=",
            "core.excludesFile=",
            "core.attributesFile=",
        ];
    }

    [Fact]
    public async Task TheFetchCarriesTheSharedListAndNoRecurseSubmodulesButNotProtocolAllowNeverAsync()
    {
        (IReadOnlyList<RecordedCall> calls, string git) = await ResolveThroughStandInAsync();

        RecordedCall fetch = Assert.Single(calls, call => call.Arguments.Contains("fetch", StringComparer.Ordinal));
        List<string> settings = Settings(fetch);
        Assert.All(SharedSettings(git), setting => Assert.Contains(setting, settings, StringComparer.Ordinal));
        Assert.DoesNotContain("protocol.allow=never", settings, StringComparer.Ordinal);
        int subcommand = fetch.Arguments.ToList().FindIndex(argument => argument is "fetch");
        Assert.Equal((settings.Count * 2) + 2, subcommand);
        Assert.Contains("--no-recurse-submodules", fetch.Arguments.Skip(subcommand), StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheFetchAllowsHttpsAloneAndLooksUpNoAskPassAsync()
    {
        (IReadOnlyList<RecordedCall> calls, _) = await ResolveThroughStandInAsync();

        RecordedCall fetch = Assert.Single(calls, call => call.Arguments.Contains("fetch", StringComparer.Ordinal));
        Assert.Equal("https", fetch.Environment["GIT_ALLOW_PROTOCOL"]);
        Assert.Equal("0", fetch.Environment["GIT_PROTOCOL_FROM_USER"]);
        Assert.Equal(string.Empty, fetch.Environment["GIT_ASKPASS"]);
        Assert.Equal("0", fetch.Environment["GIT_TERMINAL_PROMPT"]);
        Assert.Equal("1", fetch.Environment["GIT_NO_LAZY_FETCH"]);
    }

    [Fact]
    public async Task TheInitCarriesTheSharedListAndProtocolAllowNeverAndNoProtocolAsync()
    {
        (IReadOnlyList<RecordedCall> calls, string git) = await ResolveThroughStandInAsync();

        RecordedCall init = Assert.Single(calls, call => call.Arguments.Contains("init", StringComparer.Ordinal));
        List<string> settings = Settings(init);
        Assert.Contains("protocol.allow=never", settings, StringComparer.Ordinal);
        Assert.All(SharedSettings(git), setting => Assert.Contains(setting, settings, StringComparer.Ordinal));
        Assert.Equal(string.Empty, init.Environment["GIT_ALLOW_PROTOCOL"]);
    }

    [Fact]
    public async Task TheFetchAndTheRevParseKeepTheirOwnTransportPolicyOnTheSameRunnerAsync()
    {
        (IReadOnlyList<RecordedCall> calls, _) = await ResolveThroughStandInAsync();

        RecordedCall fetch = Assert.Single(calls, call => call.Arguments.Contains("fetch", StringComparer.Ordinal));
        RecordedCall revParse = Assert.Single(calls, call => call.Arguments.Contains("rev-parse", StringComparer.Ordinal));
        Assert.Equal("https", fetch.Environment["GIT_ALLOW_PROTOCOL"]);
        _ = Assert.Single(Settings(fetch), setting => setting is "core.fsmonitor=false");
        Assert.DoesNotContain("protocol.allow=never", Settings(fetch), StringComparer.Ordinal);
        Assert.Contains("protocol.allow=never", Settings(revParse), StringComparer.Ordinal);
        Assert.Equal(string.Empty, revParse.Environment["GIT_ALLOW_PROTOCOL"]);
    }

    [Fact]
    public async Task TheRevParseAfterTheFetchRunsWithProtocolAllowNeverAndNoProtocolAsync()
    {
        (IReadOnlyList<RecordedCall> calls, string git) = await ResolveThroughStandInAsync();

        RecordedCall revParse = Assert.Single(calls, call => call.Arguments.Contains("rev-parse", StringComparer.Ordinal));
        List<string> settings = Settings(revParse);
        Assert.Contains("protocol.allow=never", settings, StringComparer.Ordinal);
        Assert.All(SharedSettings(git), setting => Assert.Contains(setting, settings, StringComparer.Ordinal));
        Assert.Equal(string.Empty, revParse.Environment["GIT_ALLOW_PROTOCOL"]);
        Assert.Equal(string.Empty, revParse.Environment["GIT_ASKPASS"]);
    }

    [Fact]
    public async Task TheFetchRunsInARepositoryOfItsOwnNeverInTheCorpusCloneAsync()
    {
        (IReadOnlyList<RecordedCall> calls, _) = await ResolveThroughStandInAsync();

        RecordedCall fetch = Assert.Single(calls, call => call.Arguments.Contains("fetch", StringComparer.Ordinal));
        int directory = fetch.Arguments.ToList().FindIndex(argument => argument is "-C") + 1;
        string fetchRepository = fetch.Arguments[directory];
        Assert.NotEqual(Clone, fetchRepository, StringComparer.Ordinal);
        Assert.StartsWith("sy11a-catalog-fetch-", Path.GetFileName(fetchRepository), StringComparison.Ordinal);
        Assert.Equal(fetchRepository, fetch.Environment["GIT_DIR"]);
        Assert.Equal("1", fetch.Environment["GIT_CONFIG_NOSYSTEM"]);
        Assert.All(calls, call => Assert.DoesNotContain(Clone, call.Arguments, StringComparer.Ordinal));
        Assert.All(calls, call => Assert.Equal(fetchRepository, call.Environment["GIT_DIR"]));
        Assert.False(Directory.Exists(fetchRepository), "a refused fetch left its repository behind");
    }

    [Fact]
    public async Task TheFetchNamesTheCorpusUrlAndThePinnedCommitAloneAsync()
    {
        (IReadOnlyList<RecordedCall> calls, _) = await ResolveThroughStandInAsync();

        RecordedCall init = Assert.Single(calls, call => call.Arguments.Contains("init", StringComparer.Ordinal));
        Assert.Contains("--template=", init.Arguments, StringComparer.Ordinal);
        Assert.Contains("--bare", init.Arguments, StringComparer.Ordinal);
        RecordedCall fetch = Assert.Single(calls, call => call.Arguments.Contains("fetch", StringComparer.Ordinal));
        Assert.Contains("protocol.version=2", Settings(fetch), StringComparer.Ordinal);
        int subcommand = fetch.Arguments.ToList().FindIndex(argument => argument is "fetch");
        Assert.Equal(
            ["fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--depth=1", Url, _commit + ":refs/sy11a/corpus"],
            fetch.Arguments.Skip(subcommand),
            StringComparer.Ordinal);
        RecordedCall revParse = Assert.Single(calls, call => call.Arguments.Contains("rev-parse", StringComparer.Ordinal));
        Assert.Equal(_commit + "^{commit}", revParse.Arguments[^1]);
    }

    // #1446: the fetch reads the operator's global config in $HOME alone (no GIT_CONFIG_GLOBAL names another file, and no
    // XDG_CONFIG_HOME moves the lookup out of $HOME); the init and the rev-parse are local reads and read none at all.
    [Fact]
    public async Task TheFetchReadsTheGlobalConfigInHomeAloneAndTheLocalReadsReadNoneAsync()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _temp.Combine("xdg"));

        (IReadOnlyList<RecordedCall> calls, _) = await ResolveThroughStandInAsync();

        RecordedCall fetch = Assert.Single(calls, call => call.Arguments.Contains("fetch", StringComparer.Ordinal));
        Assert.False(fetch.Environment.ContainsKey("GIT_CONFIG_GLOBAL"), "the fetch names a global config file");
        Assert.Equal("1", fetch.Environment["GIT_CONFIG_NOSYSTEM"]);
        Assert.All(calls, call => Assert.False(call.Environment.ContainsKey("XDG_CONFIG_HOME"), string.Join(' ', call.Arguments)));
        RecordedCall[] local = [.. calls.Where(call => !call.Arguments.Contains("fetch", StringComparer.Ordinal))];
        Assert.NotEmpty(local);
        Assert.All(local, call => Assert.Equal("/dev/null", call.Environment["GIT_CONFIG_GLOBAL"]));
    }
}
