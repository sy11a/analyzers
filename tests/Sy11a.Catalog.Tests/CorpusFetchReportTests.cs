using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// What the corpus fetch reports when its git fails (N13 slice C): the stderr of the fetch reaches the audit escaped - a
/// control character, a backtick, a backslash and a newline of git's own text cannot forge a line, an escape or a code span
/// of the report (m6) - and the fetch says "timed out" for the timeout kind of the runner alone, never for a refusal whose
/// words happen to hold those words (the kind is typed, the message is not read). Seen through a stand-in <c>git</c> outside
/// the repository that answers the init and the rev-parse and fails the fetch. The <c>PATH</c> and <c>TMPDIR</c> are process
/// wide and are put back. Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CorpusFetchReportTests : IDisposable
{
    private const string Url = "https://corpus.example.invalid/repo.git";

    private static readonly string _commit = new('c', 40);

    private readonly StandInGit _standIn = new("TMPDIR");

    private readonly TempDirectory _temp = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _standIn.Dispose();
        _temp.Dispose();
    }

    // The stand-in answers every call with exit 0 and runs `onFetch` for the fetch alone.
    private async Task<RevisionResult> ResolveWithFetchAsync(string onFetch)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a shell script");
        string repository = _temp.Combine("repo");
        _ = Directory.CreateDirectory(Path.Combine(repository, ".git"));
        string bin = Directory.CreateDirectory(_temp.Combine("bin")).FullName;
        _ = await _standIn.InstallAsync(
            bin,
            "#!/bin/sh\nPATH=/usr/bin:/bin\nexport PATH\ncase \" $* \" in\n*\" fetch \"*)\n" + onFetch + "\n;;\nesac\nexit 0\n",
            Token);

        // The stand-in sits in a user-owned directory, which the ownership check of git (#1042) refuses: the seam answers
        // it as root-owned, so these rows pin what the fetch reports, and nothing else.
        OwnershipReadSeam.SetRootOwned();
        return await CorpusRevision.ResolveAsync(CorpusEntryJson.Entry(repository, "HEAD", Url, _commit), noFetch: false, Token);
    }

    [Fact]
    public async Task AFailedFetch_ReportsTheStderrOfGitEscapedAsync()
    {
        RevisionResult result = await ResolveWithFetchAsync(
            "printf 'bad\\001tick`slash\\\\lit\\\\u000A\\nforged: line\\n' >&2\nexit 1");

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Equal(@"git fetch exit code 1: bad\u0001tick\u0060slash\\lit\\u000A\u000Aforged: line", result.Error);
    }

    [Fact]
    public async Task AFailedFetchWithASilentGit_ReportsTheExitCodeAndNoTextAsync()
    {
        RevisionResult result = await ResolveWithFetchAsync("exit 1");

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.Equal("git fetch exit code 1: ", result.Error);
    }

    [Fact]
    public async Task ARefusalWhoseWordsSayTimedOut_IsNotReportedAsTheFetchTimeoutAsync()
    {
        // The fetch repository is made under TMPDIR, and its path is a word of the runner's refusal (the command it ran):
        // a refusal that is no timeout then holds the words "timed out" all the same.
        string tmp = Directory.CreateDirectory(_temp.Combine("timed out")).FullName;
        Environment.SetEnvironmentVariable("TMPDIR", tmp + Path.DirectorySeparatorChar);

        RevisionResult result = await ResolveWithFetchAsync("head -c 200000 /dev/zero\nexit 0");

        Assert.Equal("fetch-failed", result.FailureStatus);
        Assert.NotNull(result.Error);
        Assert.Contains("output larger than", result.Error, StringComparison.Ordinal);
        Assert.Contains("timed out", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("git fetch timed out after", result.Error, StringComparison.Ordinal);
    }
}
