using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The head read of the deps gate (issue #975): the revision's commit resolved once and its tree listed once, and the listing held
/// to the shared tree-listing rules before anything walks it - the indexes of the projects walk would grow with the square of a
/// hostile path. The refusal keeps its own subject ("the head tree"), so the message says which listing it is about: the settings
/// view of the gate says "the commit's tree" and the read that answers from a listing says "the listing". The hostile path of the
/// fixture is never a path of the disk: it is staged in the index and written as a tree, so a path of 129 segments is a path of the
/// commit.
/// </summary>
public sealed class HeadCommitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadAsync_ACommitThatListsAPathOf129Segments_IsRefusedWithTheSubjectOfTheHeadTreeAsync()
    {
        string? problem = await ProblemOfAsync();

        Assert.NotNull(problem);
        Assert.StartsWith("the head tree lists a path 129 segments deep", problem, StringComparison.Ordinal);
        Assert.Contains("past the cap of 128", problem, StringComparison.Ordinal);

        // The subject of the settings view of the gate ("the commit's tree") and the subject of the read that answers from a
        // listing ("the listing") are the words of the other readers: a message of this read must not borrow them.
        Assert.DoesNotContain("the commit's tree", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("the listing", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_ACommitThatListsAPathOf128Segments_IsReadAndNotRefusedAsync()
    {
        // The path of the control is one segment short of the cap: the listing of an honest commit is read as it is, so the caps
        // are the only reason a commit is refused here.
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string commit = await CommitWithPathAsync(repository, 128);

        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, commit, Token);

        Assert.False(read.HasProblem, read.Problem);
        Assert.NotNull(read.Head);
    }

    // The problem the read of a commit whose tree holds a path of 129 segments answers with.
    private static async Task<string?> ProblemOfAsync()
    {
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        string commit = await CommitWithPathAsync(repository, 129);

        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, commit, Token);

        return read.Problem;
    }

    // A commit whose tree holds one path of the given number of segments: the path is staged in the index and written as a tree,
    // so it is a path of the commit and not a path of the disk - a file system would not hold it.
    private static async Task<string> CommitWithPathAsync(TempRepository repository, int segments)
    {
        RepositoryFiles.Write(repository, "hostile.txt", "hello\n");
        string blob = (await GitCli.RunAsync(repository.WorkDirectory, Token, "hash-object", "-w", "--", "hostile.txt")).Trim();
        string path = string.Join('/', Enumerable.Repeat("a", segments));
        _ = await GitCli.RunAsync(repository.WorkDirectory, Token, "update-index", "--add", "--cacheinfo", "100644," + blob + "," + path);
        string tree = (await GitCli.RunAsync(repository.WorkDirectory, Token, "write-tree")).Trim();
        return (await GitCli.RunAsync(repository.WorkDirectory, Token, "commit-tree", "-m", "hostile", tree)).Trim();
    }
}
