using Sy11a.Docs.Repository;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The blob read of the docs gate's git client against a real git (#781, N13 slice C): the sizes of the objects come from
/// <c>cat-file --batch-check</c> first, and only the blobs at or under the bound are read by <c>cat-file --batch</c>, in groups
/// of at most four mebibytes. The answer keeps the order and the length of the ids: a blob above the bound and an object that
/// is no blob are null in their places, an id named twice is answered twice, and an id the repository holds no object for is
/// the git failure of a broken repository.
/// </summary>
public sealed class GitCliReadBlobsTests
{
    private const int Bound = 16;

    private const int Mebibyte = 1024 * 1024;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A blob a byte above the bound between small ones is null in its place; the blob at the bound and the small ones are read.
    [Fact]
    public async Task ABlobAboveTheBoundAmongSmallOnesIsNullInItsPlaceAndTheOthersAreReadInOrderAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string atBound = new('b', Bound);
        string[] ids =
        [
            await fixture.WriteBlobAsync("first\n"),
            await fixture.WriteBlobAsync(atBound),
            await fixture.WriteBlobAsync(new string('o', Bound + 1)),
            await fixture.WriteBlobAsync("last\n"),
        ];

        IReadOnlyList<string?> texts = await new GitCli(fixture.Root).ReadBlobsAsync(ids, Bound, bytes => GitCli.DecodeUtf8(bytes), Token);

        string?[] expected = ["first\n", atBound, null, "last\n"];
        Assert.Equal(expected, texts);
    }

    // A tree and a commit are no blobs, small as they are: null in their places, the blobs around them read.
    [Fact]
    public async Task ATreeOrACommitAmongTheIdsIsNullInItsPlaceAndTheBlobsAreReadAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("a.md=a\n");
        string tree = (await fixture.GitAsync("write-tree")).Trim();
        string commit = (await fixture.GitAsync("commit-tree", tree, "-m", "c")).Trim();
        string[] ids = [await fixture.WriteBlobAsync("a\n"), tree, commit, await fixture.WriteBlobAsync("b\n")];

        IReadOnlyList<string?> texts = await new GitCli(fixture.Root).ReadBlobsAsync(ids, 4096, bytes => GitCli.DecodeUtf8(bytes), Token);

        string?[] expected = ["a\n", null, null, "b\n"];
        Assert.Equal(expected, texts);
    }

    // An object the repository lost is found lost by the size check, before any byte is read: the failure of an answer that is
    // no failure of the runner (no exit code, the None kind), naming the lost id.
    [Fact]
    public async Task AnIdTheRepositoryHoldsNoObjectForIsAGitFailureOfTheSizeCheckAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string kept = await fixture.WriteBlobAsync("kept\n");
        string lost = await fixture.WriteBlobAsync("lost\n");
        File.Delete(Path.Combine(fixture.Root, ".git", "objects", lost[..2], lost[2..]));

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await new GitCli(fixture.Root).ReadBlobsAsync([kept, lost], 4096, bytes => GitCli.DecodeUtf8(bytes), Token));

        Assert.Equal(GitReadBreachKind.None, exception.Kind);
        Assert.Null(exception.ExitCode);
        Assert.Equal(["cat-file", "--batch-check"], exception.Arguments, StringComparer.Ordinal);
        Assert.EndsWith("the repository holds no object for '" + lost + "', an object the index names.", exception.Message, StringComparison.Ordinal);
    }

    // Three blobs of 3 MiB under a bound of 4 MiB are three groups of the batch: all three are read, in their order.
    [Fact]
    public async Task KeptBlobsAboveTheBoundOfAGroupAreAllReadInTheirOrderAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string[] contents = [.. "abc".Select(letter => new string(letter, 3 * Mebibyte))];
        List<string> ids = [];
        foreach (string content in contents)
        {
            ids.Add(await fixture.WriteBlobAsync(content));
        }

        IReadOnlyList<string?> texts = await new GitCli(fixture.Root).ReadBlobsAsync(ids, 4 * Mebibyte, bytes => GitCli.DecodeUtf8(bytes), Token);

        string?[] expected = [.. contents];
        Assert.Equal(expected, texts);
    }

    // An id named twice is answered in each of its places, a kept blob and a blob above the bound alike.
    [Fact]
    public async Task AnIdNamedTwiceIsAnsweredInEachOfItsPlacesAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string one = await fixture.WriteBlobAsync("one\n");
        string two = await fixture.WriteBlobAsync("two\n");
        string big = await fixture.WriteBlobAsync(new string('o', Bound + 1));

        IReadOnlyList<string?> texts = await new GitCli(fixture.Root).ReadBlobsAsync([one, big, two, one, big], Bound, bytes => GitCli.DecodeUtf8(bytes), Token);

        string?[] expected = ["one\n", null, "two\n", "one\n", null];
        Assert.Equal(expected, texts);
    }
}
