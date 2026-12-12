using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The repository-root probe runs on the bounded core (#1246 item 4): both pipes are pumped while git runs, so a git that
/// writes more than a pipe holds is read and judged instead of blocking until the probe's deadline; its stderr is kept to
/// its first 64 KiB and its escaped text to the sanitiser's cap, and a stdout or a stderr past its bound is refused as the
/// breach it is. Driven with a planted git as the only entry of the <c>PATH</c>; the tests change the <c>PATH</c> and the
/// current directory of the process, and put them back. POSIX shell only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitRepositoryRootBoundedProbeTests : IDisposable
{
    // The refusal of a probe that ran past its deadline: the words the probe has always used.
    private const string DidNotAnswer = "git did not answer the repository-root probe within 5 seconds";

    // The cap of the escaped text of a stderr: 4 KiB of characters.
    private const int EscapedCap = 4 * 1024;

    // The note of a stderr the runner kept only the first 64 KiB of: the note of every bounded git run.
    private const string BytesNote = "\n[stderr truncated at 65536 bytes]";

    // The note of a stderr whose bytes were whole but whose escaped text ran past the sanitiser's cap.
    private const string EscapedNote = "\n[stderr truncated at 4096 characters]";

    // The refusal of a probe whose stdout ran past its 64 KiB cap: the core's own breach text, exactly.
    private const string StdoutBreach = "git rev-parse --show-toplevel: output larger than 65536 bytes";

    private readonly ProcessStateScope _state = new("GIT_DIR", "GIT_WORK_TREE", "LANGUAGE", "LC_ALL");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-gitroot-bounded-").FullName);

    public GitRepositoryRootBoundedProbeTests()
    {
        // Outside every fixture: the resolver skips PATH entries below the current directory.
        string outside = Path.Combine(_base, "outside");
        _ = Directory.CreateDirectory(outside);
        Directory.SetCurrentDirectory(outside);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private string CreateDirectory(string name)
    {
        string directory = Path.Combine(_base, name);
        _ = Directory.CreateDirectory(directory);
        return directory;
    }

    // A planted git as the only entry of the PATH, answered as root-owned; the script finds its own tools.
    private async Task PlantGitAsync(string body)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the planted git is a shell script");
        string bin = CreateDirectory("bin");
        _ = await PlantedGit.PlantAsync(bin, "#!/bin/sh\nPATH=/usr/bin:/bin\nexport PATH\n" + body + "\n", Token);
        ProcessStateScope.SetPath(bin);
        RootOwnedSeam.Set();
    }

    [Fact]
    public async Task AStderrLargerThanAPipeHolds_IsReadAndRefusedWithItsFirstWordsAsync()
    {
        // A megabyte of stderr: far more than a pipe holds, far less than the ceiling of the drain.
        await PlantGitAsync("printf 'fatal: ' >&2\nhead -c 1000000 /dev/zero | tr '\\0' x >&2\nexit 128");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.Equal("fatal: " + new string('x', EscapedCap - "fatal: ".Length) + BytesNote, probe.Refusal);
    }

    [Fact]
    public async Task AStderrWholeButPastTheEscapedCap_CarriesTheNoteOfTheEscapedCapAsync()
    {
        // 2000 control bytes: whole inside the 64 KiB the runner keeps, but six characters each once escaped.
        await PlantGitAsync("printf 'fatal: ' >&2\nhead -c 2000 /dev/zero | tr '\\0' '\\001' >&2\nexit 128");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        int escapes = (EscapedCap - "fatal: ".Length) / "\\u0001".Length;
        string expected = "fatal: " + string.Concat(Enumerable.Repeat("\\u0001", escapes)) + EscapedNote;
        Assert.Equal(expected, probe.Refusal);
    }

    [Fact]
    public async Task AStderrPastTheCeilingOfTheDrain_IsRefusedAsTheBreachAsync()
    {
        await PlantGitAsync("head -c 4000000 /dev/zero | tr '\\0' x >&2\nexit 128");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.Contains("error output larger than", probe.Refusal, StringComparison.Ordinal);
        Assert.NotEqual(DidNotAnswer, probe.Refusal, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AStdoutPastItsCap_IsRefusedAsTheBreachAsync()
    {
        await PlantGitAsync("head -c 1000000 /dev/zero | tr '\\0' x\nexit 0");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.NotNull(probe.Refusal);
        Assert.Equal(StdoutBreach, probe.Refusal);
    }

    [Fact]
    public async Task AGitThatNeverAnswers_IsRefusedInTheProbesOwnWordsAsync()
    {
        await PlantGitAsync("exec sleep 60");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Null(probe.Root);
        Assert.Equal(DidNotAnswer, probe.Refusal);
    }

    [Fact]
    public async Task ARootOnStdout_IsTheToplevelAsync()
    {
        string root = CreateDirectory("root");
        await PlantGitAsync($"printf '%s\\n' '{root}'");

        GitProbeResult probe = GitRepositoryRoot.ShowToplevel(CreateDirectory("plain"));

        Assert.Equal(root, probe.Root);
        Assert.Null(probe.Refusal);
    }
}
