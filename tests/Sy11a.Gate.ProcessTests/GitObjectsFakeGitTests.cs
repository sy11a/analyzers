using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The bounded runner behind the object reads (case 0011 R-005), driven through <see cref="GitObjects"/> with a fake
/// <c>git</c> script planted as the only entry of the <c>PATH</c>: the arguments and the environment git is started with, the
/// exit codes, the output caps of both pipes with the kill of a git that never stops, the message sanitiser, the strict decode,
/// the cancellation that kills the process, and a git that cannot be found. Unix only: the fake git is a shell script.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitObjectsFakeGitTests : IDisposable
{
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    private const string ResolveText = "git rev-parse --verify --end-of-options HEAD^{commit}";

    private static readonly string[] _variables =
    [
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_NO_LAZY_FETCH",
        "GIT_NO_REPLACE_OBJECTS",
        "GIT_ALLOW_PROTOCOL",
        "GIT_PROTOCOL_FROM_USER",
        "GIT_TERMINAL_PROMPT",
        "LC_ALL",
        "LANGUAGE",
    ];

    private readonly ProcessStateScope _state = new(_variables);

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-fakegit-").FullName);

    private readonly string _root;

    private readonly string _bin;

    public GitObjectsFakeGitTests()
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
        // answers it as root-owned, so these rows keep pinning how git is started and read, and nothing else.
        RootOwnedSeam.Set();
    }

    // ---- what git is started with

    [Fact]
    public async Task Git_IsStartedInTheRootWithTheApplySettingsAheadOfTheArgumentsAsync()
    {
        string output = Path.Combine(_base, "out");
        _ = Directory.CreateDirectory(output);
        PlantGit($"printf '%s\\n' \"$@\" > '{output}/args'\npwd > '{output}/pwd'\necho {Oid}");

        string oid = await GitObjects.ResolveCommitAsync(_root, "HEAD", Token);

        Assert.Equal(Oid, oid);

        string[] arguments = await File.ReadAllLinesAsync(Path.Combine(output, "args"), Token);

        // The transport opt-out is the pair GitEnvironment.Apply inserts at the very front.
        Assert.Equal(["-c", "protocol.allow=never"], arguments[..2], StringComparer.Ordinal);

        // The read's own arguments are the tail, behind the settings.
        Assert.Equal(["rev-parse", "--verify", "--end-of-options", "HEAD^{commit}"], arguments[^4..], StringComparer.Ordinal);

        // Everything in front of the tail is a `-c` pair: the shared list of
        // GitEnvironment.Apply, then the runner's own two pairs. The pairs fill
        // the front, so the settings are an even number of entries.
        string[] settings = arguments[..^4];
        Assert.Equal(0, settings.Length % 2);

        List<string> values = [];
        for (int i = 0; i < settings.Length; i += 2)
        {
            Assert.Equal("-c", settings[i], StringComparer.Ordinal);
            values.Add(settings[i + 1]);
        }

        // The settings that close a config key of the code under review: the shared
        // list's credential.helper and core.fsmonitor, and the runner's own
        // core.untrackedCache and core.quotePath.
        Assert.Contains("credential.helper=", values, StringComparer.Ordinal);
        Assert.Contains("core.fsmonitor=false", values, StringComparer.Ordinal);
        Assert.Contains("core.untrackedCache=false", values, StringComparer.Ordinal);
        Assert.Contains("core.quotePath=false", values, StringComparer.Ordinal);

        Assert.Equal(_root, (await File.ReadAllTextAsync(Path.Combine(output, "pwd"), Token)).Trim());
    }

    [Fact]
    public async Task Git_IsStartedWithTheReadEnvironmentWhateverTheCallersEnvironmentSaysAsync()
    {
        string output = Path.Combine(_base, "out");
        _ = Directory.CreateDirectory(output);
        PlantGit($"env > '{output}/env'\necho {Oid}");
        Environment.SetEnvironmentVariable("GIT_DIR", "/nowhere/.git");
        Environment.SetEnvironmentVariable("GIT_WORK_TREE", "/nowhere");
        Environment.SetEnvironmentVariable("GIT_NO_LAZY_FETCH", "0");
        Environment.SetEnvironmentVariable("GIT_NO_REPLACE_OBJECTS", "0");
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file:ssh:ext");
        Environment.SetEnvironmentVariable("GIT_PROTOCOL_FROM_USER", "1");
        Environment.SetEnvironmentVariable("GIT_TERMINAL_PROMPT", "1");
        Environment.SetEnvironmentVariable("LC_ALL", "de_DE.UTF-8");
        Environment.SetEnvironmentVariable("LANGUAGE", "de");

        _ = await GitObjects.ResolveCommitAsync(_root, "HEAD", Token);

        string[] lines = await File.ReadAllLinesAsync(Path.Combine(output, "env"), Token);
        Assert.Contains("GIT_NO_LAZY_FETCH=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_NO_REPLACE_OBJECTS=1", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_ALLOW_PROTOCOL=", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_PROTOCOL_FROM_USER=0", lines, StringComparer.Ordinal);
        Assert.Contains("GIT_TERMINAL_PROMPT=0", lines, StringComparer.Ordinal);
        Assert.Contains("LC_ALL=C.UTF-8", lines, StringComparer.Ordinal);
        Assert.DoesNotContain(lines, line => line.StartsWith("GIT_DIR=", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.StartsWith("GIT_WORK_TREE=", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.StartsWith("LANGUAGE=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Git_IsStartedWithItsStandardInputClosedAsync()
    {
        string output = Path.Combine(_base, "out");
        _ = Directory.CreateDirectory(output);
        PlantGit($"if read line; then echo data > '{output}/stdin'; else echo eof > '{output}/stdin'; fi\necho {Oid}");

        _ = await GitObjects.ResolveCommitAsync(_root, "HEAD", Token);

        Assert.Equal("eof", (await File.ReadAllTextAsync(Path.Combine(output, "stdin"), Token)).Trim());
    }

    // ---- the answers

    [Fact]
    public async Task AnExitCodeOtherThanZero_IsTheFailedReadWithGitsStandardErrorAsync()
    {
        PlantGit("echo boom >&2\nexit 3");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(ResolveText + " failed (exit 3): boom", ex.Message);
    }

    [Fact]
    public async Task AnExitCodeOtherThanZeroWithNoStandardError_SaysEmptyAsync()
    {
        PlantGit("exit 5");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(ResolveText + " failed (exit 5): <empty>", ex.Message);
    }

    [Fact]
    public async Task StandardErrorOnASuccessfulRun_IsNotAFailureAsync()
    {
        PlantGit($"echo warning >&2\necho {Oid}");

        Assert.Equal(Oid, await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));
    }

    [Fact]
    public async Task AnAnswerThatIsNoObjectId_IsRefusedWithTheAnswerQuotedAsync()
    {
        PlantGit("echo hello");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(ResolveText + " answered 'hello', which is not an object id", ex.Message);
    }

    [Fact]
    public async Task NoAnswerAtAll_IsRefusedAsync()
    {
        PlantGit("exit 0");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(ResolveText + " answered '', which is not an object id", ex.Message);
    }

    [Fact]
    public async Task OutputThatIsNotUtf8_IsRefusedByTheStrictDecodeAsync()
    {
        PlantGit("printf '\\377\\376'");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(
            ResolveText + ": output is not valid UTF-8 (UTF-16 or another encoding is not read)",
            ex.Message);
    }

    // ---- the caps and the kill

    [Fact]
    public async Task AGitThatNeverStopsWriting_IsKilledAtTheCapAndTheMessageNamesTheCapAsync()
    {
        PlantGit("exec yes");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(_root, Oid, 1000, Token));

        Assert.Equal($"git ls-tree -r -l -z --full-tree {Oid}: output larger than 1000 bytes", ex.Message);
    }

    [Fact]
    public async Task OutputPastTheCapWithAFailingExit_IsStillTheCapMessageAsync()
    {
        PlantGit("head -c 2000 /dev/zero | tr '\\0' a\nexit 1");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(_root, Oid, 1000, Token));

        Assert.Equal($"git ls-tree -r -l -z --full-tree {Oid}: output larger than 1000 bytes", ex.Message);
    }

    [Fact]
    public async Task AGitThatNeverStopsWritingStandardError_IsKilledAtItsCeilingAsync()
    {
        PlantGit("exec yes err 1>&2");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(ResolveText + ": error output larger than 67108864 bytes", ex.Message);
    }

    [Fact]
    public async Task StandardErrorInAMessage_IsSanitisedControlsAndBidiControlsBecomeQuestionMarksAsync()
    {
        PlantGit("printf 'bad \\033[2J line\\nforged: x \\342\\200\\256 end \\342\\200\\250 sep' >&2\nexit 1");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(ResolveText + " failed (exit 1): bad ?[2J line?forged: x ? end ? sep", ex.Message);
    }

    [Fact]
    public async Task StandardErrorInAMessage_IsCappedAt300CharactersAsync()
    {
        PlantGit("head -c 1000 /dev/zero | tr '\\0' a >&2\nexit 1");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(ResolveText + " failed (exit 1): " + new string('a', 300), ex.Message);
    }

    // ---- the listing's records

    [Fact]
    public async Task AWellFormedRecord_IsAnEntryAsync()
    {
        PlantGit("printf '100644 blob " + Oid + "       5\\ta.txt\\0'");

        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(_root, Oid, 1000, Token);

        Assert.Equal([new GitTreeEntry("100644", GitTreeEntryType.Blob, Oid, 5, "a.txt")], entries);
    }

    [Fact]
    public async Task ARecordThatDoesNotParse_FailsTheWholeListingAndIsNotSkippedAsync()
    {
        PlantGit("printf '100644 blob " + Oid + "       5\\ta.txt\\0garbage\\0'");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(_root, Oid, 1000, Token));

        Assert.Equal($"git ls-tree -r -l -z --full-tree {Oid} answered an entry that does not parse: garbage", ex.Message);
    }

    [Fact]
    public async Task ARecordInAMessage_IsSanitisedAsync()
    {
        PlantGit("printf 'bad\\001record\\0'");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(_root, Oid, 1000, Token));

        Assert.EndsWith("does not parse: bad?record", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyRecordBeforeTheEnd_FailsTheListingAsync()
    {
        PlantGit("printf '100644 blob " + Oid + "       5\\ta.txt\\0\\0'");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(_root, Oid, 1000, Token));

        Assert.Equal($"git ls-tree -r -l -z --full-tree {Oid} answered an empty entry before the end", ex.Message);
    }

    [Fact]
    public async Task ARecordThatIsNotUtf8_FailsTheWholeListingAsync()
    {
        PlantGit("printf '\\377\\0'");

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ListTreeAsync(_root, Oid, 1000, Token));

        Assert.EndsWith("output is not valid UTF-8 (UTF-16 or another encoding is not read)", ex.Message, StringComparison.Ordinal);
    }

    // ---- cancellation

    [Fact]
    public async Task ACancellationWhileGitRuns_KillsGitAndPropagatesAsync()
    {
        string pidFile = Path.Combine(_base, "pid");
        PlantGit($"echo $$ > '{pidFile}'\nexec sleep 60");
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Task<string> run = GitObjects.ResolveCommitAsync(_root, "HEAD", cancel.Token);
        while (!File.Exists(pidFile) || new FileInfo(pidFile).Length is 0)
        {
            await Task.Delay(50, Token);
        }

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
        string pid = (await File.ReadAllTextAsync(pidFile, Token)).Trim();
        for (int attempt = 0; attempt < 200 && Directory.Exists("/proc/" + pid); attempt++)
        {
            await Task.Delay(50, Token);
        }

        Assert.False(Directory.Exists("/proc/" + pid), "the git outlived the cancellation");
    }

    [Fact]
    public async Task ATokenCancelledBeforeTheStart_StartsNoGitAsync()
    {
        string marker = Path.Combine(_base, "ran");
        PlantGit($"touch '{marker}'\necho {Oid}");

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", new CancellationToken(canceled: true)));

        Assert.False(File.Exists(marker), "git started although the token was cancelled");
    }

    // ---- no git

    [Fact]
    public async Task WithNoGitOnThePath_TheReadFailsClosedWithTheNotFoundMessageAsync()
    {
        ProcessStateScope.SetPath(PlantedGit.CreateEmptyBin(_base));

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(async () => await GitObjects.ResolveCommitAsync(_root, "HEAD", Token));

        Assert.Equal(
            ResolveText + ": could not start git: git was not found on an absolute PATH entry outside the repository",
            ex.Message);
    }

    [Fact]
    public async Task AGitInsideTheRepositoryOnThePath_IsNeverRunAsync()
    {
        (string repository, string bin, string marker) = await PlantedGit.PlantInRepositoryAsync(_base, Token);
        ProcessStateScope.SetPath(bin);

        GitReadException ex = await Assert.ThrowsAsync<GitReadException>(
            async () => await GitObjects.ResolveCommitAsync(repository, "HEAD", Token));

        Assert.Contains("git was not found on an absolute PATH entry outside the repository", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the git planted in the repository ran");
    }
}
