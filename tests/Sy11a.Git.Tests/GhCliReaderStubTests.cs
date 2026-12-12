using System.Runtime.Versioning;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Tests;

/// <summary>
/// The gh reader against a stub <c>gh</c> first on <c>PATH</c> (0010 R-005, R-011): what it asks, and how it answers when gh
/// finds the pull request, does not find it, is not logged in or cannot reach GitHub. No test reaches the real gh or the network.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class GhCliReaderStubTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static StubGh NewStub(Func<string, StubGh> create)
    {
        string directory = Path.Combine(Path.GetTempPath(), "sy11a-git-test-gh-" + Guid.NewGuid().ToString("N"));
        return create(directory);
    }

    /// <summary>
    /// A repository root that is not an ancestor of the stub directory (both are siblings under the temp directory): the
    /// trusted gh lookup drops every PATH entry at or below the root, so the stub must live outside it.
    /// </summary>
    private static string NewRepositoryRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-git-test-root-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(root);
        return root;
    }

    private static async Task<T> WithStubAsync<T>(StubGh gh, Func<GhCliReader, Task<T>> action)
    {
        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        string root = NewRepositoryRoot();
        try
        {
            Environment.SetEnvironmentVariable("PATH", gh.Directory + Path.PathSeparator + previousPath);
            OwnershipReadSeam.SetRootOwned();
            return await action(new GhCliReader(root));
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Directory.Delete(gh.Directory, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    // #972, the trusted gh lookup (GhCliReader.RunAsync): a hostile gh committed under the repository root and first on the
    // PATH is never the one that runs - the lookup drops every entry at or below the root - and the trusted stub gh behind it
    // answers. Reverting the lookup (the bare "gh" start) would run the hostile one first: the marker appears.
    //
    // A NOTE FOR THE REVIEWER (the vacuity round): this pin is a PAIR, not a single revert. The lookup refuses an entry at or
    // below the root by TWO checks - the lexical one (the entry's full path against the root) and the real-directory one (the
    // entry after following links) - and the plant here sits under the root by BOTH measures, so either check alone still
    // drops it (defence in depth). Removing only the lexical check, or only the real-directory check, leaves these rows green
    // by design; the row fails only when BOTH are removed (or the whole lookup is reverted to the bare "gh" start).
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_hostile_gh_first_on_PATH_under_the_root_is_never_run_and_the_trusted_gh_answersAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hostile gh is a POSIX shell script");
        string root = NewRepositoryRoot();
        string marker = Path.Combine(Path.GetTempPath(), "sy11a-git-test-hostile-" + Guid.NewGuid().ToString("N"));
        PlantHostileGh(Path.Combine(root, "bin"), marker);
        StubGh trusted = NewStub(directory => StubGh.Answering(directory));
        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable(
                "PATH",
                Path.Combine(root, "bin") + Path.PathSeparator + trusted.Directory + Path.PathSeparator + previousPath);
            OwnershipReadSeam.SetRootOwned();

            GitHubAnswer<PullRequestText> answer = await new GhCliReader(root).ReadPullRequestAsync(7, Token);

            Assert.False(File.Exists(marker), "the reader ran the gh committed under the repository root");
            Assert.True(answer.IsFound, answer.Reason);
            _ = Assert.Single(trusted.Calls);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("PATH", previousPath);
            File.Delete(marker);
            Directory.Delete(trusted.Directory, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    // The same plant with NO trusted gh behind it: the answer is "unavailable" with the lookup's own reason, and the hostile
    // gh is still not started. Same pair as the row above: the lexical and the real-directory check each drop the plant on
    // their own, so only removing BOTH (defence in depth) breaks this row - not a single revert.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_hostile_gh_under_the_root_alone_is_unavailable_and_never_runAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the hostile gh is a POSIX shell script");
        string root = NewRepositoryRoot();
        string marker = Path.Combine(Path.GetTempPath(), "sy11a-git-test-hostile-" + Guid.NewGuid().ToString("N"));
        PlantHostileGh(Path.Combine(root, "bin"), marker);
        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", Path.Combine(root, "bin"));

            GitHubAnswer<PullRequestText> answer = await new GhCliReader(root).ReadPullRequestAsync(7, Token);

            Assert.False(File.Exists(marker), "the reader ran the gh committed under the repository root");
            Assert.True(answer.IsUnavailable);
            Assert.Equal("no trusted PATH entry holds gh", answer.Reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            File.Delete(marker);
            Directory.Delete(root, recursive: true);
        }
    }

    // #1042: gh is started only when it passes the ownership check docker, tar and bwrap pass. A gh planted in a user-owned
    // directory of a trusted PATH entry (~/.local/bin) is refused with the check's text - the plant's directory, the
    // violated condition and the noun "gh executable" - the answer is "unavailable", and the plant is never started. The
    // real ownership read runs here (no seam): the stub's directory is the test user's own.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_user_owned_gh_on_a_trusted_PATH_entry_is_refused_and_never_runAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the ownership check reads Linux's libc stat");
        string root = NewRepositoryRoot();
        string marker = Path.Combine(Path.GetTempPath(), "sy11a-git-test-planted-" + Guid.NewGuid().ToString("N"));
        string bin = Path.Combine(Path.GetTempPath(), "sy11a-git-test-plant-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(bin);
        string gh = Path.Combine(bin, "gh");
        await File.WriteAllTextAsync(gh, "#!/bin/sh\n: > '" + marker + "'\nexit 0\n", Token);
        File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin);

            GitHubAnswer<PullRequestText> answer = await new GhCliReader(root).ReadPullRequestAsync(7, Token);

            Assert.False(File.Exists(marker), "the reader ran the user-owned gh");
            Assert.True(answer.IsUnavailable);
            Assert.Contains(bin, answer.Reason, StringComparison.Ordinal);
            Assert.Contains("not root (uid 0)", answer.Reason, StringComparison.Ordinal);
            Assert.Contains("gh executable", answer.Reason, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Directory.Delete(bin, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    // The control of the row above: the same user-owned stub, answered as root-owned through the seam, passes the check and
    // IS started - so the refusal comes from the ownership check and from nothing else about the fixture.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task The_same_gh_answered_as_root_owned_through_the_seam_is_runAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stub gh is a POSIX shell script");
        StubGh gh = NewStub(directory => StubGh.Answering(directory));

        GitHubAnswer<PullRequestText> answer = await WithStubAsync(gh, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsFound, answer.Reason);
    }

    [UnsupportedOSPlatform("windows")]
    private static void PlantHostileGh(string directory, string marker)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "gh");
        File.WriteAllText(path, "#!/bin/sh\n: > '" + marker + "'\nexit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public async Task A_pull_request_gh_knows_is_foundAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Answering(directory, baseRefName: "release"));
        IReadOnlyList<IReadOnlyList<string>> calls = [];

        GitHubAnswer<PullRequestText> answer = await WithStubAsync(gh, async reader =>
        {
            GitHubAnswer<PullRequestText> result = await reader.ReadPullRequestAsync(7, Token);
            calls = gh.Calls;
            return result;
        });

        Assert.True(answer.IsFound);
        Assert.False(answer.IsNotFound);
        Assert.False(answer.IsUnavailable);
        PullRequestText text = Assert.IsType<PullRequestText>(answer.Value);
        Assert.Equal(7, text.Number);
        Assert.Equal("feat: stubbed", text.Title);
        Assert.Equal("stubbed body", text.Body);
        Assert.Equal("release", text.BaseRef);
        Assert.Equal("feature/x", text.HeadRef);
        Assert.Equal("OPEN", text.State);
        IReadOnlyList<string> call = Assert.Single(calls);
        Assert.Equal(["pr", "view", "7", "--json", GhCliReader.PullRequestFields], call, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_pull_request_gh_does_not_know_is_not_foundAsync()
    {
        StubGh gh = NewStub(directory => StubGh.NotFound(directory));

        GitHubAnswer<PullRequestText> answer = await WithStubAsync(gh, async reader => await reader.ReadPullRequestAsync(99, Token));

        Assert.True(answer.IsNotFound);
        Assert.False(answer.IsFound);
        Assert.Null(answer.Value);
    }

    [Fact]
    public async Task A_gh_that_is_not_logged_in_is_unavailable_and_says_soAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Unauthenticated(directory));

        GitHubAnswer<PullRequestText> answer = await WithStubAsync(gh, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsUnavailable);
        Assert.StartsWith("gh is not authenticated: ", answer.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gh_that_cannot_reach_github_is_unavailable_with_its_own_lineAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Offline(directory));

        GitHubAnswer<PullRequestText> answer = await WithStubAsync(gh, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsUnavailable);
        Assert.Contains("api.github.com", answer.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_gh_prints_that_is_not_json_is_unavailableAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Printing(directory, "not json"));

        GitHubAnswer<PullRequestText> answer = await WithStubAsync(gh, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsUnavailable);
        Assert.StartsWith("gh printed an answer the reader does not understand: ", answer.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_gh_is_unavailableAsync()
    {
        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        string root = NewRepositoryRoot();
        try
        {
            Environment.SetEnvironmentVariable("PATH", Path.Combine(Path.GetTempPath(), "sy11a-git-test-no-gh-" + Guid.NewGuid().ToString("N")));
            GhCliReader reader = new(root);

            GitHubAnswer<PullRequestText> answer = await reader.ReadPullRequestAsync(7, Token);

            Assert.True(answer.IsUnavailable);
            Assert.Equal("no trusted PATH entry holds gh", answer.Reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_number_that_is_a_pull_request_is_one_and_the_call_names_the_repositoryAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Printing(directory, "{\"number\":5,\"pull_request\":{\"url\":\"u\"}}"));
        IReadOnlyList<IReadOnlyList<string>> calls = [];

        GitHubAnswer<bool> answer = await WithStubAsync(gh, async reader =>
        {
            GitHubAnswer<bool> result = await reader.IsPullRequestAsync("sy11a/sy11a_analyzers", 5, Token);
            calls = gh.Calls;
            return result;
        });

        Assert.True(answer.IsFound);
        Assert.True(answer.Value);
        IReadOnlyList<string> call = Assert.Single(calls);
        Assert.Equal(["api", "repos/sy11a/sy11a_analyzers/issues/5"], call, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_number_that_is_an_issue_is_not_a_pull_request_and_the_working_directory_repository_is_the_defaultAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Printing(directory, "{\"number\":5,\"title\":\"an issue\"}"));
        IReadOnlyList<IReadOnlyList<string>> calls = [];

        GitHubAnswer<bool> answer = await WithStubAsync(gh, async reader =>
        {
            GitHubAnswer<bool> result = await reader.IsPullRequestAsync(ownerRepo: null, number: 5, Token);
            calls = gh.Calls;
            return result;
        });

        Assert.True(answer.IsFound);
        Assert.False(answer.Value);
        IReadOnlyList<string> call = Assert.Single(calls);
        Assert.Equal(["api", "repos/{owner}/{repo}/issues/5"], call, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_number_gh_does_not_know_is_not_foundAsync()
    {
        StubGh gh = NewStub(directory => StubGh.NotFound(directory));

        GitHubAnswer<bool> answer = await WithStubAsync(gh, async reader => await reader.IsPullRequestAsync(ownerRepo: " ", number: 99, Token));

        Assert.True(answer.IsNotFound);
    }

    [Fact]
    public async Task An_issue_read_with_an_offline_gh_is_unavailableAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Offline(directory));

        GitHubAnswer<bool> answer = await WithStubAsync(gh, async reader => await reader.IsPullRequestAsync("o/r", 5, Token));

        Assert.True(answer.IsUnavailable);
        Assert.Contains("api.github.com", answer.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("no trusted PATH entry", answer.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_read_throws_and_does_not_answerAsync()
    {
        StubGh gh = NewStub(directory => StubGh.Answering(directory));
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await WithStubAsync(gh, async reader => await reader.ReadPullRequestAsync(7, cancelled.Token)));
    }

    // #912: the environment the gh child received, read from the file the stub script wrote with `env` - the evidence is the
    // child's own view, not the start info. The ambient variables are set for the one call and put back even when it fails.
    private static async Task<IReadOnlyDictionary<string, string>> ReceivedEnvironmentAsync(
        StubGh gh,
        string root,
        IReadOnlyDictionary<string, string> ambient)
    {
        Dictionary<string, string?> previous = [with(StringComparer.Ordinal)];
        try
        {
            OwnershipReadSeam.SetRootOwned();
            foreach ((string name, string value) in ambient)
            {
                previous[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, value);
            }

            GitHubAnswer<PullRequestText> answer = await new GhCliReader(root).ReadPullRequestAsync(7, Token);
            Assert.True(answer.IsFound, answer.Reason);
            return gh.ReceivedEnvironment;
        }
        finally
        {
            OwnershipReadSeam.Reset();
            foreach ((string name, string? value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    private static string PathWith(StubGh gh)
        => string.Join(Path.PathSeparator, gh.Directory, "/usr/bin", "/bin");

    // #912, the strip: an inherited name that points gh's git at a foreign repository (the GIT_ family goes by prefix) is
    // absent from the child; so is a name of the other swept families.
    [Theory]
    [InlineData("GIT_DIR")]
    [InlineData("GIT_WORK_TREE")]
    [InlineData("GIT_INDEX_FILE")]
    [InlineData("GIT_OBJECT_DIRECTORY")]
    [InlineData("GIT_CONFIG_PARAMETERS")]
    [InlineData("GIT_SSH_COMMAND")]
    [InlineData("LD_PRELOAD")]
    [InlineData("PAGER")]
    [UnsupportedOSPlatform("windows")]
    public async Task An_inherited_variable_the_gate_strips_does_not_reach_the_gh_childAsync(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stub gh is a POSIX shell script");
        StubGh gh = NewStub(directory => StubGh.Answering(directory));
        string root = NewRepositoryRoot();
        try
        {
            IReadOnlyDictionary<string, string> received = await ReceivedEnvironmentAsync(
                gh,
                root,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = PathWith(gh), [name] = "/nowhere/foreign" });

            Assert.DoesNotContain(name, received.Keys, StringComparer.Ordinal);
            Assert.Contains("PATH", received.Keys, StringComparer.Ordinal);
        }
        finally
        {
            Directory.Delete(gh.Directory, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    // #912, the gate's own words: set after the strip, so an ambient value of the same name does not win.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task The_gh_child_gets_the_gates_own_git_wordsAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stub gh is a POSIX shell script");
        StubGh gh = NewStub(directory => StubGh.Answering(directory));
        string root = NewRepositoryRoot();
        try
        {
            IReadOnlyDictionary<string, string> received = await ReceivedEnvironmentAsync(
                gh,
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["PATH"] = PathWith(gh),
                    ["GIT_TERMINAL_PROMPT"] = "1",
                    ["GIT_ALLOW_PROTOCOL"] = "https",
                    ["GIT_PROTOCOL_FROM_USER"] = "1",
                    ["GIT_NO_LAZY_FETCH"] = "0",
                });

            Assert.Equal("1", received["GIT_NO_LAZY_FETCH"]);
            Assert.Equal("1", received["GIT_NO_REPLACE_OBJECTS"]);
            Assert.Equal("0", received["GIT_TERMINAL_PROMPT"]);
            Assert.Equal(string.Empty, received["GIT_ALLOW_PROTOCOL"]);
            Assert.Equal("0", received["GIT_PROTOCOL_FROM_USER"]);
        }
        finally
        {
            Directory.Delete(gh.Directory, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    // #912: gh's own variables are not in the strip's families (GH_ is not GIT_) and survive; the reader's explicit removal
    // of the repository variable still holds, and its own two values are set.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task The_gh_child_keeps_its_token_and_host_and_loses_the_repository_variableAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stub gh is a POSIX shell script");
        StubGh gh = NewStub(directory => StubGh.Answering(directory));
        string root = NewRepositoryRoot();
        try
        {
            IReadOnlyDictionary<string, string> received = await ReceivedEnvironmentAsync(
                gh,
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["PATH"] = PathWith(gh),
                    ["GH_TOKEN"] = "token-gh",
                    ["GITHUB_TOKEN"] = "token-github",
                    ["GH_HOST"] = "ghe.example.test",
                    ["GH_REPO"] = "foreign/repository",
                });

            Assert.Equal("token-gh", received["GH_TOKEN"]);
            Assert.Equal("token-github", received["GITHUB_TOKEN"]);
            Assert.Equal("ghe.example.test", received["GH_HOST"]);
            Assert.DoesNotContain("GH_REPO", received.Keys, StringComparer.Ordinal);
            Assert.Equal("1", received["GH_PROMPT_DISABLED"]);
            Assert.Equal("1", received["NO_COLOR"]);
        }
        finally
        {
            Directory.Delete(gh.Directory, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    // #912, the filtered PATH (SafePath): the ambient PATH carries an empty entry, a relative one and one under the repository
    // root - each dropped - between entries it keeps (a sibling directory, the stub's own directory, which is outside the root,
    // and /usr/bin). The stub is found by full path since #972, so keeping its directory is not needed for the run.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task The_gh_child_runs_with_the_gates_filtered_PATH_not_the_ambient_oneAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stub gh is a POSIX shell script");
        StubGh gh = NewStub(directory => StubGh.Answering(directory));
        string root = NewRepositoryRoot();
        string underRoot = Path.Combine(root, "planted-bin");
        string kept = Path.Combine(Path.GetTempPath(), "sy11a-git-test-kept-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(underRoot);
        _ = Directory.CreateDirectory(kept);
        try
        {
            string ambient = string.Join(
                Path.PathSeparator,
                string.Empty,
                "relative-planted-bin",
                underRoot,
                kept,
                gh.Directory,
                "/usr/bin",
                "/bin");

            IReadOnlyDictionary<string, string> received = await ReceivedEnvironmentAsync(
                gh,
                root,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = ambient });

            string[] entries = received["PATH"].Split(Path.PathSeparator);
            Assert.DoesNotContain(string.Empty, entries, StringComparer.Ordinal);
            Assert.DoesNotContain("relative-planted-bin", entries, StringComparer.Ordinal);
            Assert.DoesNotContain(underRoot, entries, StringComparer.Ordinal);
            Assert.Contains(kept, entries, StringComparer.Ordinal);
            Assert.Contains(gh.Directory, entries, StringComparer.Ordinal);
            Assert.Contains("/usr/bin", entries, StringComparer.Ordinal);
        }
        finally
        {
            Directory.Delete(kept, recursive: true);
            Directory.Delete(gh.Directory, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    // #912, ApplyEnvironment and not Apply: the `-c` pairs belong to the git variant, gh has no `-c`. The argument log of the
    // stub is the evidence: both calls the reader makes carry their own arguments alone.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task The_gh_child_arguments_carry_no_git_c_pairsAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stub gh is a POSIX shell script");
        StubGh gh = NewStub(directory => StubGh.Answering(directory));
        IReadOnlyList<IReadOnlyList<string>> calls = [];

        _ = await WithStubAsync(gh, async reader =>
        {
            _ = await reader.ReadPullRequestAsync(7, Token);
            _ = await reader.IsPullRequestAsync("o/r", 5, Token);
            calls = gh.Calls;
            return 0;
        });

        Assert.Equal(2, calls.Count);
        Assert.Equal(["pr", "view", "7", "--json", GhCliReader.PullRequestFields], calls[0], StringComparer.Ordinal);
        Assert.Equal(["api", "repos/o/r/issues/5"], calls[1], StringComparer.Ordinal);
        foreach (IReadOnlyList<string> call in calls)
        {
            Assert.DoesNotContain("-c", call, StringComparer.Ordinal);
            Assert.DoesNotContain("protocol.allow=never", call, StringComparer.Ordinal);
        }
    }
}
