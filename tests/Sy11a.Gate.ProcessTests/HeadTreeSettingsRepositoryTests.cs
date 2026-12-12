using Sy11a.Gate.Settings;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The commit-listing read of the head-tree settings view (issue #975) against a real repository: the read that lists the commit's
/// tree itself holds the listing to the shared tree-listing rules before anything walks it, and the refusal keeps its own subject
/// ("the commit's tree") - the read that answers from a listing the caller holds says "the listing" instead, so the message says
/// which listing it is about. The hostile path of the fixture is never a path of the disk: it is staged in the index and written
/// as a tree, so a path of 129 segments is a path of the commit.
/// </summary>
public sealed class HeadTreeSettingsRepositoryTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-headtree-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => PlantedGit.RemoveQuietly(_base);

    [Fact]
    public async Task ReadAsync_ACommitThatListsAPathOf129Segments_IsRefusedWithTheSubjectOfTheCommitsTreeAsync()
    {
        string? problem = await ProblemOfAsync(129);

        Assert.NotNull(problem);
        Assert.StartsWith("the commit's tree lists a path 129 segments deep", problem, StringComparison.Ordinal);
        Assert.Contains("past the cap of 128", problem, StringComparison.Ordinal);

        // The subject of the read that answers from a listing ("the listing") and the subject of the head read of the deps gate
        // ("the head tree") are the words of the other readers: a message of this read must not borrow them.
        Assert.DoesNotContain("the listing", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("the head tree", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_ACommitThatListsAPathOf128Segments_IsReadAndNotRefusedAsync()
    {
        // The path of the control is one segment short of the cap: the listing of an honest commit is read as it is, so the caps
        // are the only reason a commit is refused here.
        (string repository, string commit) = await RepositoryWithPathAsync(128);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(repository, commit, Token);

        Assert.False(read.HasProblem, read.Problem);
        Assert.NotNull(read.Repository);
    }

    // The problem the read of a commit whose tree holds a path of the given number of segments answers with.
    private async Task<string?> ProblemOfAsync(int segments)
    {
        (string repository, string commit) = await RepositoryWithPathAsync(segments);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(repository, commit, Token);

        return read.Problem;
    }

    // A repository whose HEAD holds one path of the given number of segments: the path is staged in the index and written as a
    // tree, so it is a path of the commit and not a path of the disk - a file system would not hold it.
    private async Task<(string Repository, string Commit)> RepositoryWithPathAsync(int segments)
    {
        string repository = Path.Combine(_base, "hostile");
        _ = Directory.CreateDirectory(repository);
        _ = await HostileRepository.SetUpAsync(repository, Token, "init", "--quiet", "--initial-branch=main");

        // The blob the hostile path holds: a file of the repository that is never staged.
        string source = Path.Combine(_base, "hostile.txt");
        await File.WriteAllTextAsync(source, "hello\n", Token);
        string blob = await HostileRepository.SetUpAsync(repository, Token, "hash-object", "-w", "--", source);

        // The path of the given number of segments, one character each: it is short enough for the character cap and deep enough
        // for the depth cap.
        string path = string.Join('/', Enumerable.Repeat("a", segments));
        _ = await HostileRepository.SetUpAsync(repository, Token, "update-index", "--add", "--cacheinfo", "100644," + blob + "," + path);
        string tree = await HostileRepository.SetUpAsync(repository, Token, "write-tree");
        string commit = await HostileRepository.SetUpAsync(repository, Token, "commit-tree", "-m", "hostile", tree);
        _ = await HostileRepository.SetUpAsync(repository, Token, "update-ref", "refs/heads/main", commit);

        return (repository, commit);
    }
}
