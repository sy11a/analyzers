using System.Diagnostics;
using System.Text;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The verdict of a run whose stdin writer failed or did not finish (#1246 items 2 and 3). A pipe that broke under the
/// write is closed as the end of the input, and the child gets the run's remaining deadline - not one fixed slice - to exit
/// and say why: its exit code and its stderr are the answer, and the failed write is the answer only when the child did not
/// explain it (an exit of zero, or no exit before the deadline). A writer that fails on its own - a cancellation that is not
/// the run's - is a failed write at once, never the timeout of the run. And an exit of zero is an answer only when the
/// write completed: a writer still in flight is waited for under the deadline, and one that never ends is the timeout.
/// Driven with a fake <c>git</c> script planted as the only entry of the <c>PATH</c>; the child that explains late waits on
/// a release file the row controls. Unix only: the fake git is a shell script.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class BoundedGitWriterVerdictTests : IDisposable
{
    private readonly ProcessStateScope _state = new(
        "GIT_DIR", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_OPTIONAL_LOCKS");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-writerverdict-").FullName);

    private readonly string _root;

    private readonly string _bin;

    public BoundedGitWriterVerdictTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
        _root = PlantedGit.CreateRepository(_base);
        _bin = Path.Combine(_base, "bin");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A bound on a run that must not hang: far above every deadline of these rows, far below the test's own patience.
    private static readonly TimeSpan _noHang = TimeSpan.FromSeconds(60);

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private void PlantGit(string body)
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "the fake git is a shell script");
        _ = PlantedGit.Plant(_bin, "#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\n" + body + "\n");
        ProcessStateScope.SetPath(_bin);
        RootOwnedSeam.Set();
    }

    // The run's failure, bounded by _noHang: a run that hangs fails the row instead of holding the test.
    private async Task<GitReadException> FailureWithinAsync(BoundedGit.GitRunOptions options)
    {
        Task<BoundedGit.GitRun> run = Task.Run(async () => await BoundedGit.RunAsync(_root, ["status"], options, Token), Token);
        GitReadException? failure = null;
        try
        {
            _ = await run.WaitAsync(_noHang, TimeProvider.System, Token);
        }
        catch (GitReadException ex)
        {
            failure = ex;
        }

        Assert.NotNull(failure);
        return failure;
    }

    // A writer whose pipe broke at once: the runner closes the pipe as the end of the input.
    private static BoundedGit.GitRunOptions BrokenPipe(TimeSpan deadline)
    {
        return new BoundedGit.GitRunOptions(1000, deadline)
        {
            StandardInputWriter = async (_, _) =>
            {
                await Task.Yield();
                throw new IOException("the pipe broke");
            },
        };
    }

    // Whether the file appears within the limit, looked for every 50 ms.
    private static async Task<bool> AppearsWithinAsync(string path, TimeSpan limit, CancellationToken ct)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (clock.Elapsed > limit)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, ct);
        }

        return true;
    }

    // ---- a pipe that broke: the child explains within the deadline

    [Fact]
    public async Task RunAsync_ABrokenPipeAndAChildThatExplainsLate_KeepsTheChildsExitAndStderrAsync()
    {
        string ready = Path.Combine(_base, "ready");
        string release = Path.Combine(_base, "release");

        // The child reads its input to the end, says it is there, and refuses only once the row releases it.
        PlantGit(
            "cat > /dev/null\n"
            + $": > '{ready}'\n"
            + $"while [ ! -e '{release}' ]; do sleep 0.05; done\n"
            + "echo refused >&2\nexit 2");
        // The run on the thread pool, so the row can act while it runs.
        Task<BoundedGit.GitRun> run = Task.Run(async () => await BoundedGit.RunAsync(_root, ["status"], BrokenPipe(TimeSpan.FromSeconds(40)), Token), Token);

        Assert.True(await AppearsWithinAsync(ready, TimeSpan.FromSeconds(20), Token), "the child never saw the end of its input");

        // The release waits past the one slice the runner used to give a child after a failed write: a runner that stopped
        // waiting has answered by now, and the release changes nothing for it. The answer itself does not depend on this
        // wait - the child is held until the release whatever the runner does.
        _ = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(2), TimeProvider.System, Token));
        await File.WriteAllTextAsync(release, string.Empty, Token);
        BoundedGit.GitRun answer = await run.WaitAsync(_noHang, TimeProvider.System, Token);

        Assert.Equal(2, answer.ExitCode);
        Assert.Equal("refused", answer.SanitisedError);
    }

    [Fact]
    public async Task RunAsync_ABrokenPipeAndAChildThatExitsZero_IsTheFailedWriteAsync()
    {
        PlantGit("cat > /dev/null\nexit 0");

        GitReadException ex = await FailureWithinAsync(BrokenPipe(TimeSpan.FromSeconds(20)));

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        Assert.Contains("could not write git's standard input: the pipe broke", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ABrokenPipeAndAChildThatNeverExits_IsTheFailedWriteAtTheDeadlineNotTheTimeoutAsync()
    {
        PlantGit("exec sleep 60");

        GitReadException ex = await FailureWithinAsync(BrokenPipe(TimeSpan.FromSeconds(2)));

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        Assert.Contains("could not write git's standard input: the pipe broke", ex.Message, StringComparison.Ordinal);
    }

    // ---- the writer's own cancellation is a failed write, never the timeout

    [Fact]
    public async Task RunAsync_AWriterThatCancelsItself_IsAFailedWriteNotATimeoutAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(20))
        {
            StandardInputWriter = async (stdin, ct) =>
            {
                await stdin.WriteAsync("partial\n"u8.ToArray(), ct);
                throw new OperationCanceledException("the writer gave up");
            },
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        _ = Assert.IsType<OperationCanceledException>(ex.InnerException);
        Assert.Contains("could not write git's standard input: the writer gave up", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_AWriterCancelledByATokenOfItsOwn_IsAFailedWriteNotATimeoutAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(20))
        {
            StandardInputWriter = async (stdin, _) =>
            {
                using CancellationTokenSource own = new();
                await own.CancelAsync();
                await stdin.WriteAsync("words\n"u8.ToArray(), own.Token);
            },
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.ReadFailure, ex.Kind);
        _ = Assert.IsType<OperationCanceledException>(ex.InnerException, exactMatch: false);
    }

    // ---- an exit of zero is an answer only when the write completed

    [Fact]
    public async Task RunAsync_AnExitOfZeroWithAWriterThatHearsTheTokenButNeverEnds_IsTheTimeoutNotAnAnswerAsync()
    {
        PlantGit("exit 0");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(2))
        {
            StandardInputWriter = async (_, ct) => await Task.Delay(Timeout.Infinite, ct),
        };

        GitReadException ex = await FailureWithinAsync(options);

        Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task RunAsync_AnExitOfZeroWithAWriterThatIgnoresTheToken_IsTheTimeoutNotAnAnswerAsync()
    {
        PlantGit("exit 0");
        using SemaphoreSlim held = new(0);
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(2))
        {
            StandardInputWriter = async (_, _) => await held.WaitAsync(CancellationToken.None),
        };

        try
        {
            GitReadException ex = await FailureWithinAsync(options);

            Assert.Equal(GitReadBreachKind.Timeout, ex.Kind);
        }
        finally
        {
            _ = held.Release();
        }
    }

    [Fact]
    public async Task RunAsync_AnExitOfZeroWithAWriterStillInFlight_EndsOnTheCallersCancellationNotAtTheDeadlineAsync()
    {
        string exited = Path.Combine(_base, "exited");

        // The child says it is about to exit and exits with zero; the writer never ends, so the runner waits for it under
        // a deadline far longer than the row's bound on the cancelled run.
        PlantGit($": > '{exited}'\nexit 0");
        using SemaphoreSlim held = new(0);
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(120))
        {
            StandardInputWriter = async (_, _) => await held.WaitAsync(CancellationToken.None),
        };
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Token);

        try
        {
            Task<BoundedGit.GitRun> run = Task.Run(async () => await BoundedGit.RunAsync(_root, ["status"], options, caller.Token), Token);
            Assert.True(await AppearsWithinAsync(exited, TimeSpan.FromSeconds(20), Token), "the child never ran");

            // Past the exit, so the runner is in the wait for the writer by now: a cancellation seen earlier ends the run
            // the same way, so the row cannot fail on the timing, only miss the wait it aims at.
            await Task.Delay(TimeSpan.FromSeconds(1), TimeProvider.System, Token);
            Stopwatch clock = Stopwatch.StartNew();
            await caller.CancelAsync();

            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await run.WaitAsync(TimeSpan.FromSeconds(30), TimeProvider.System, Token));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "the cancelled run waited for the writer's deadline");
        }
        finally
        {
            _ = held.Release();
        }
    }

    [Fact]
    public async Task RunAsync_AnExitOfZeroAfterAWriterThatCompleted_IsTheAnswerAsync()
    {
        PlantGit("cat");
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(20))
        {
            StandardInputWriter = async (stdin, ct) =>
            {
                await stdin.WriteAsync("one\n"u8.ToArray(), ct);
                await stdin.FlushAsync(ct);
            },
        };

        BoundedGit.GitRun run = await Task.Run(async () => await BoundedGit.RunAsync(_root, ["status"], options, Token), Token).WaitAsync(_noHang, TimeProvider.System, Token);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("one\n", Encoding.UTF8.GetString(run.OutputMemory.Span));
    }

    [Fact]
    public async Task RunAsync_ARefusalWithAWriterStillInFlight_KeepsTheChildsExitAndStderrAsync()
    {
        PlantGit("echo refused >&2\nexit 3");
        using SemaphoreSlim held = new(0);
        BoundedGit.GitRunOptions options = new(1000, TimeSpan.FromSeconds(20))
        {
            StandardInputWriter = async (_, _) => await held.WaitAsync(CancellationToken.None),
        };

        try
        {
            BoundedGit.GitRun run = await Task.Run(async () => await BoundedGit.RunAsync(_root, ["status"], options, Token), Token).WaitAsync(_noHang, TimeProvider.System, Token);

            Assert.Equal(3, run.ExitCode);
            Assert.Equal("refused", run.SanitisedError);
        }
        finally
        {
            _ = held.Release();
        }
    }
}
