using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.Tests;

/// <summary>
/// The gh reader on the gate's bounded runner (#1219 item 3), against stub <c>gh</c> scripts first on <c>PATH</c>: each way the
/// run fails is the reader's own "unavailable" wording (a start that fails, a deadline, stdout past its cap, stderr past its
/// cap), a caller's cancellation still throws and kills the tree, and a gh inside the caps answers as before. Unix only.
/// </summary>
[Collection(InProcessGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class GhCliReaderBoundedRunTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewDirectory(string prefix)
        => Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));

    // The reader runs with the stub first on the PATH and the ownership read answered as root-owned (the stub is a user's
    // own script); the PATH, the seam and both directories are put back whatever happens.
    private static async Task<T> WithGhAsync<T>(string ghDirectory, Func<GhCliReader, Task<T>> action)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stub gh is a POSIX shell script");
        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        string root = NewDirectory("sy11a-git-test-root-");
        _ = Directory.CreateDirectory(root);
        try
        {
            Environment.SetEnvironmentVariable("PATH", ghDirectory + Path.PathSeparator + previousPath);
            OwnershipReadSeam.SetRootOwned();
            return await action(new GhCliReader(root));
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Directory.Delete(ghDirectory, recursive: true);
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WaitForPidAsync(string pidFile)
    {
        for (int attempt = 0; attempt < 200 && (!File.Exists(pidFile) || new FileInfo(pidFile).Length is 0); attempt++)
        {
            await Task.Delay(50, Token);
        }

        Assert.True(File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, "the gh never started");
    }

    private static async Task AssertGoneAsync(string pidFile)
    {
        string pid = (await File.ReadAllTextAsync(pidFile, Token)).Trim();
        for (int attempt = 0; attempt < 200 && Directory.Exists("/proc/" + pid); attempt++)
        {
            await Task.Delay(50, Token);
        }

        Assert.False(Directory.Exists("/proc/" + pid), "the gh's child outlived the run");
    }

    [Fact]
    public async Task A_gh_that_cannot_start_is_unavailable_and_says_soAsync()
    {
        string directory = NewDirectory("sy11a-git-test-gh-");
        _ = Directory.CreateDirectory(directory);
        string gh = Path.Combine(directory, "gh");
        await File.WriteAllTextAsync(gh, "#!/nonexistent/interpreter\nexit 0\n", Token);
        File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        GitHubAnswer<PullRequestText> answer = await WithGhAsync(directory, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsUnavailable);
        Assert.StartsWith("gh failed to start: ", answer.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gh_past_the_deadline_is_unavailable_and_its_child_is_killedAsync()
    {
        string directory = NewDirectory("sy11a-git-test-gh-");
        string pidFile = directory + "-pid";
        StubGh gh = StubGh.Scripted(directory, $"sleep 120 &\necho $! > '{pidFile}'\nwait");
        try
        {
            GitHubAnswer<PullRequestText> answer = await WithGhAsync(gh.Directory, async reader => await reader.ReadPullRequestAsync(7, Token));

            Assert.True(answer.IsUnavailable);
            Assert.Equal("gh timed out after 30 s", answer.Reason);
            await AssertGoneAsync(pidFile);
        }
        finally
        {
            File.Delete(pidFile);
        }
    }

    [Fact]
    public async Task A_gh_that_prints_more_than_the_stdout_cap_is_unavailable_and_not_cut_shortAsync()
    {
        StubGh gh = StubGh.Scripted(
            NewDirectory("sy11a-git-test-gh-"),
            "head -c " + (GhCliReader.OutputCapBytes + 4096).ToString(CultureInfo.InvariantCulture) + " /dev/zero | tr '\\0' x\nexit 0");

        GitHubAnswer<PullRequestText> answer = await WithGhAsync(gh.Directory, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsUnavailable);
        Assert.Equal($"gh printed more than {GhCliReader.OutputCapBytes} bytes on stdout", answer.Reason);
    }

    [Fact]
    public async Task A_gh_that_prints_more_than_the_stderr_cap_is_unavailable_even_when_it_failsAsync()
    {
        StubGh gh = StubGh.Scripted(
            NewDirectory("sy11a-git-test-gh-"),
            "head -c " + (GhCliReader.ErrorCapBytes + 4096).ToString(CultureInfo.InvariantCulture) + " /dev/zero | tr '\\0' e >&2\nexit 1");

        GitHubAnswer<PullRequestText> answer = await WithGhAsync(gh.Directory, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsUnavailable);
        Assert.Equal($"gh printed more than {GhCliReader.ErrorCapBytes} bytes on stderr", answer.Reason);
    }

    [Fact]
    public async Task A_gh_inside_both_caps_answers_as_beforeAsync()
    {
        StubGh gh = StubGh.Answering(NewDirectory("sy11a-git-test-gh-"));

        GitHubAnswer<PullRequestText> answer = await WithGhAsync(gh.Directory, async reader => await reader.ReadPullRequestAsync(7, Token));

        Assert.True(answer.IsFound, answer.Reason);
    }

    [Fact]
    public async Task A_cancellation_while_gh_runs_throws_and_kills_its_childAsync()
    {
        string directory = NewDirectory("sy11a-git-test-gh-");
        string pidFile = directory + "-pid";
        StubGh gh = StubGh.Scripted(directory, $"sleep 120 &\necho $! > '{pidFile}'\nwait");
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        try
        {
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                Task<GitHubAnswer<PullRequestText>> running = WithGhAsync(
                    gh.Directory, async reader => await reader.ReadPullRequestAsync(7, cancel.Token));
                await WaitForPidAsync(pidFile);
                await cancel.CancelAsync();
                _ = await running;
            });
            await AssertGoneAsync(pidFile);
        }
        finally
        {
            File.Delete(pidFile);
        }
    }
}
