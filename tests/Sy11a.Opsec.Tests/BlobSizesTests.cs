using Sy11a.Gate.GitProcess;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The sizes of the index blobs in process (case 0013 R-003): one <c>git cat-file --batch-check</c> answers every oid, and an
/// answer in no form the gate reads - an object that is no blob - fails the read closed, quoting the answer through the
/// runner's one sanitiser (m3 of the review of #1300/#1305). Every object is synthetic.
/// </summary>
public sealed class BlobSizesTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-opsec-sizes-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task<string> RepositoryAsync()
    {
        string repository = await RealGit.InitAsync(_base, "repo", Token);
        RealGit.Write(repository, "README.md", "a clean readme\n");
        _ = await RealGit.CommitAllAsync(repository, Token, "root");
        return repository;
    }

    [Fact]
    public async Task A_blob_answers_its_sizeAsync()
    {
        string repository = await RepositoryAsync();
        string blob = await RealGit.ParseAsync(repository, "HEAD:README.md", Token);

        IReadOnlyDictionary<string, long> sizes = await BlobSizes.ReadAsync(repository, [blob], Token);

        Assert.Equal(15L, Assert.Single(sizes, pair => pair.Key == blob).Value);
    }

    [Fact]
    public async Task An_object_that_is_no_blob_fails_the_read_closed_quoting_the_answerAsync()
    {
        string repository = await RepositoryAsync();
        string tree = await RealGit.ParseAsync(repository, "HEAD^{tree}", Token);

        GitReadException refused = await Assert.ThrowsAsync<GitReadException>(async () => await BlobSizes.ReadAsync(repository, [tree], Token));

        Assert.StartsWith("git cat-file --batch-check: answered '" + tree + " tree ", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("', which is no answer git --batch-check writes", refused.Message, StringComparison.Ordinal);
    }
}
