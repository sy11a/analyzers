using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The affected-mode git calls and the filter-driver read on the bounded runner (#941, #889), driven with a fake
/// <c>git</c> script planted as the only entry of the <c>PATH</c>: the exit code handed back to the caller instead of a
/// refusal, the lenient decode of the streams, the output cap and the deadline, and the cancellation that kills git before
/// it propagates. Unix only: the fake git is a shell script.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitChangesBoundedRunnerTests : IDisposable
{
    private readonly ProcessStateScope _state = new("GIT_INDEX_FILE");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-boundedrun-").FullName);

    private readonly string _root;

    private readonly string _bin;

    public GitChangesBoundedRunnerTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
        _root = PlantedGit.CreateRepository(_base);
        _bin = Path.Combine(_base, "bin");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    // The fake git is the only entry of the PATH; the script itself finds the tools it uses.
    private void PlantGit(string body)
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the fake git is a shell script");
        _ = PlantedGit.Plant(_bin, "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\n" + body + "\n");
        ProcessStateScope.SetPath(_bin);

        // The fake git sits in a user-owned directory, which the ownership check of git (#1042) refuses: the seam
        // answers it as root-owned, so these rows keep pinning how the runner judges the fake git, and nothing else.
        RootOwnedSeam.Set();
    }

    // The fake git writes its pid first; a git that never started fails the test here, not at the run's token.
    private static async Task WaitForPidAsync(string pidFile)
    {
        for (int attempt = 0; attempt < 200 && (!File.Exists(pidFile) || new FileInfo(pidFile).Length is 0); attempt++)
        {
            await Task.Delay(50, Token);
        }

        Assert.True(File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, "the fake git never started");
    }

    private static async Task AssertGoneAsync(string pidFile)
    {
        string pid = (await File.ReadAllTextAsync(pidFile, Token)).Trim();
        for (int attempt = 0; attempt < 200 && Directory.Exists("/proc/" + pid); attempt++)
        {
            await Task.Delay(50, Token);
        }

        Assert.False(Directory.Exists("/proc/" + pid), "the git outlived the run");
    }

    // ---- BoundedGit.RunAsync: the exit code is the caller's

    [Fact]
    public async Task RunAsync_ANonZeroExit_IsReturnedWithBothStreamsAsync()
    {
        PlantGit("echo out\necho err >&2\nexit 3");

        BoundedGit.GitRun run = await BoundedGit.RunAsync(
            _root, ["status"], new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.Equal(3, run.ExitCode);
        Assert.Equal("out\n", System.Text.Encoding.UTF8.GetString(run.Output.Span));
        Assert.Equal("err\n", System.Text.Encoding.UTF8.GetString(run.ErrorOutput.Span));
    }

    [Fact]
    public async Task RunBytesAsync_ANonZeroExit_StillThrowsAsync()
    {
        PlantGit("echo err >&2\nexit 3");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunBytesAsync(_root, ["status"], 1000, deadline: null, Token));

        Assert.Equal("git status failed (exit 3): err", ex.Message);
    }

    [Fact]
    public async Task RunAsync_AnOutputOverTheCap_FailsClosedEvenWithAZeroExitAsync()
    {
        PlantGit("exec yes");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(
                _root, ["status"], new BoundedGit.GitRunOptions(1000, Deadline: null), Token));

        Assert.Equal("git status: output larger than 1000 bytes", ex.Message);
    }

    [Fact]
    public async Task RunAsync_APastTheDeadline_KillsTheTreeBeforeTheFailureAsync()
    {
        string pidFile = Path.Combine(_base, "pid");
        PlantGit($"echo $$ > '{pidFile}'\nexec sleep 60");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(
                _root, ["status"], new BoundedGit.GitRunOptions(1000, TimeSpan.FromSeconds(1)), Token));

        Assert.Equal("git status: timed out after 1s", ex.Message);
        await AssertGoneAsync(pidFile);
    }

    // A limit under five milliseconds - the last of a caller's budget handed to one run - is named in whole milliseconds,
    // rounded up, never as "0s"; a limit of a second or more keeps its seconds (the row above).
    [Theory]
    [InlineData(30_000L, "git status: timed out after 3ms")]
    [InlineData(5_000L, "git status: timed out after 1ms")]
    [InlineData(15_000_000L, "git status: timed out after 1.5s")]
    public async Task RunAsync_ASmallDeadline_IsNamedAsTheLimitItWasAsync(long ticks, string message)
    {
        PlantGit("exec sleep 60");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunAsync(
                _root, ["status"], new BoundedGit.GitRunOptions(1000, TimeSpan.FromTicks(ticks)), Token));

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task RunAsync_AnExtraEnvironmentWord_RunsAfterTheSharedEnvironmentStripAsync()
    {
        string output = Path.Combine(_base, "env");
        PlantGit($"env > '{output}'\nprintf '%s\\n' \"$@\" >> '{output}'");
        Environment.SetEnvironmentVariable("GIT_INDEX_FILE", "/nowhere/index");
        BoundedGit.GitRunOptions options = new(1000, Deadline: null)
        {
            ExtraEnvironment = [new("GIT_INDEX_FILE", "/explicit/index")],
        };

        BoundedGit.GitRun run = await BoundedGit.RunAsync(_root, ["status"], options, Token);

        Assert.Equal(0, run.ExitCode);
        string[] lines = await File.ReadAllLinesAsync(output, Token);
        Assert.Contains("GIT_INDEX_FILE=/explicit/index", lines, StringComparer.Ordinal);
    }

    // ---- stderr past the kept cap is drained, not a breach

    [Fact]
    public async Task RunAsync_MoreThan64KiBOfStandardError_AndExitZero_IsASuccessAsync()
    {
        PlantGit("echo out\nhead -c 200000 /dev/zero | tr '\\0' w >&2");

        BoundedGit.GitRun run = await BoundedGit.RunAsync(
            _root, ["status"], new BoundedGit.GitRunOptions(1000, Deadline: null), Token);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("out\n", System.Text.Encoding.UTF8.GetString(run.Output.Span));
        Assert.Equal(64 * 1024, run.ErrorOutput.Length);
        Assert.True(run.ErrorTruncated);
    }

    [Fact]
    public async Task GitChanges_MoreThan64KiBOfWarnings_AndExitZero_IsASuccessAsync()
    {
        PlantGit("echo out\nhead -c 200000 /dev/zero | tr '\\0' w >&2");

        string output = await GitChanges.RunGitAsync(_root, ["status"], hint: string.Empty, tempIndex: null, Token);

        Assert.Equal("out\n", output);
    }

    [Fact]
    public async Task GitChanges_MoreThan64KiBOfStandardError_AndExitOne_CarriesTheTruncatedTextAsync()
    {
        PlantGit("echo first line >&2\nhead -c 200000 /dev/zero | tr '\\0' w >&2\nexit 1");

        AffectedException ex = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.RunGitAsync(_root, ["status"], hint: string.Empty, tempIndex: null, Token));

        Assert.StartsWith(@"git status failed (exit 1): first line\u000Awww", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith("[stderr truncated at 65536 bytes]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunBytesAsync_MoreThan64KiBOfStandardError_AndExitOne_EndsTheMessageWithTheTruncationNoteAsync()
    {
        PlantGit("echo first line >&2\nhead -c 200000 /dev/zero | tr '\\0' w >&2\nexit 1");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunBytesAsync(_root, ["status"], 1000, deadline: null, Token));

        // The runner sanitises the untrusted stderr: the newline inside it is rendered as '?'.
        Assert.StartsWith("git status failed (exit 1): first line?www", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith("[stderr truncated at 65536 bytes]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunBytesAsync_AShortStandardError_AndExitOne_CarriesNoTruncationNoteAsync()
    {
        PlantGit("echo err >&2\nexit 1");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await BoundedGit.RunBytesAsync(_root, ["status"], 1000, deadline: null, Token));

        Assert.DoesNotContain("truncated", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ACancellationWhileGitHoldsAPipeOpenAfterItsExit_IsSeenWithinASliceAsync()
    {
        // git writes its pid and exits at once; a background child keeps stdout open for 60 s. The cancel comes once git
        // is gone (its pid left /proc, so it was reaped) while the run still waits on the held pipe.
        string pidFile = Path.Combine(_base, "pid");
        PlantGit($"echo $$ > '{pidFile}'\nsleep 60 &\nexit 0");
        using CancellationTokenSource cancel = new();
        Task<BoundedGit.GitRun> run = BoundedGit.RunAsync(
            _root, ["status"], new BoundedGit.GitRunOptions(1000, TimeSpan.FromMinutes(5)), cancel.Token);
        await WaitForPidAsync(pidFile);
        await AssertGoneAsync(pidFile);
        Assert.False(run.IsCompleted, "the run ended with git: the held pipe did not keep it waiting");
        await cancel.CancelAsync();

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        OperationCanceledException? canceled = null;
        try
        {
            _ = await run.WaitAsync(limit.Token);
        }
        catch (OperationCanceledException exception)
        {
            canceled = exception;
        }

        Assert.NotNull(canceled);
        Assert.True(run.IsCanceled, "the cancellation was not seen within 20 s of the call");
    }

    // ---- GitChanges: what the callers saw before the runner

    [Fact]
    public async Task GitChanges_AFailingGit_IsAnAffectedExceptionWithTheTrimmedStderrAsync()
    {
        PlantGit("echo '  boom  ' >&2\nexit 3");

        AffectedException ex = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.RunGitAsync(_root, ["status"], hint: string.Empty, tempIndex: null, Token));

        Assert.Equal("git status failed (exit 3): boom", ex.Message);
    }

    [Fact]
    public async Task GitChanges_TheOutput_IsDecodedLenientlyWithTheByteOrderMarkConsumedAsync()
    {
        PlantGit("printf '\\357\\273\\277a\\377b'");

        string output = await GitChanges.RunGitAsync(_root, ["status"], hint: string.Empty, tempIndex: null, Token);

        Assert.Equal("a�b", output);
    }

    [Fact]
    public async Task GitChanges_TheGitIsStartedWithAClosedStandardInputAsync()
    {
        PlantGit("cat\necho done");

        string output = await GitChanges.RunGitAsync(_root, ["status"], hint: string.Empty, tempIndex: null, Token);

        Assert.Equal("done\n", output);
    }

    [Fact]
    public async Task GitChanges_ACancellationWhileGitRuns_KillsGitBeforeItPropagatesAsync()
    {
        string pidFile = Path.Combine(_base, "pid");
        PlantGit($"echo $$ > '{pidFile}'\nexec sleep 60");
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Task<string> run = GitChanges.RunGitAsync(_root, ["status"], hint: string.Empty, tempIndex: null, cancel.Token);
        await WaitForPidAsync(pidFile);

        await cancel.CancelAsync();

        OperationCanceledException? canceled = null;
        try
        {
            _ = await run;
        }
        catch (OperationCanceledException exception)
        {
            canceled = exception;
        }

        Assert.NotNull(canceled);
        await AssertGoneAsync(pidFile);
    }

    // ---- GitFilterDrivers: exit 1 is the empty answer, the rest fails closed

    [Fact]
    public async Task FilterDrivers_ExitOne_IsTheEmptyAnswerAsync()
    {
        PlantGit("exit 1");

        IReadOnlyList<string> settings = await GitFilterDrivers.NeutralizingArgumentsAsync(_root, gitDirectory: null, Token);

        Assert.Empty(settings);
    }

    [Fact]
    public async Task FilterDrivers_AnotherNonZeroExit_IsAnIOExceptionWithTheStderrAsync()
    {
        PlantGit("echo boom >&2\nexit 2");

        IOException ex = await Assert.ThrowsAsync<IOException>(
            async () => await GitFilterDrivers.NeutralizingArgumentsAsync(_root, gitDirectory: null, Token));

        Assert.Equal("git config --null --get-regexp ^filter\\. failed (exit 2): boom", ex.Message);
    }

    // #1246: the failure carries the run's sanitised stderr, not git's raw bytes: a control character, a backtick, a
    // backslash and a line break of the repository's text are escaped, so the stderr cannot forge a line of the failure.
    [Fact]
    public async Task FilterDrivers_AnotherNonZeroExit_CarriesTheStderrEscapedAsync()
    {
        PlantGit("printf 'bad\\001tick`slash\\\\lit\\\\u000A\\nforged: line\\n' >&2\nexit 2");

        IOException ex = await Assert.ThrowsAsync<IOException>(
            async () => await GitFilterDrivers.NeutralizingArgumentsAsync(_root, gitDirectory: null, Token));

        Assert.Equal(
            @"git config --null --get-regexp ^filter\. failed (exit 2): bad\u0001tick\u0060slash\\lit\\u000A\u000Aforged: line",
            ex.Message);
    }

    [Fact]
    public async Task FilterDrivers_AnAnswerOverTheCap_IsAnIOExceptionNotAnEmptyAnswerAsync()
    {
        PlantGit("head -c 20000000 /dev/zero");

        IOException ex = await Assert.ThrowsAsync<IOException>(
            async () => await GitFilterDrivers.NeutralizingArgumentsAsync(_root, gitDirectory: null, Token));

        Assert.Contains("output larger than 16777216 bytes", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilterDrivers_ACancellationWhileGitRuns_KillsGitAndPropagatesAsync()
    {
        string pidFile = Path.Combine(_base, "pid");
        PlantGit($"echo $$ > '{pidFile}'\nexec sleep 60");
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Task<IReadOnlyList<string>> run = GitFilterDrivers.NeutralizingArgumentsAsync(_root, gitDirectory: null, cancel.Token);
        await WaitForPidAsync(pidFile);

        await cancel.CancelAsync();

        OperationCanceledException? canceled = null;
        try
        {
            _ = await run;
        }
        catch (OperationCanceledException exception)
        {
            canceled = exception;
        }

        Assert.NotNull(canceled);
        await AssertGoneAsync(pidFile);
    }
}
