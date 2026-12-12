using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A repository's <c>refs/replace</c> cannot make a gate's git answer one object with another's content (#893). The control
/// shows the plain git does follow the replace ref; the gate's reads (<see cref="GitChanges"/>) see the object's own content.
/// Real git, no network.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitReplaceObjectsAttackTests : IDisposable
{
    private const string Original = "original\n";
    private const string Replacement = "replacement\n";

    private readonly ProcessStateScope _state = new("GIT_NO_REPLACE_OBJECTS", "GIT_REPLACE_REF_BASE");

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-replace-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private sealed record Fixture(string Repository, string BlobA, string FirstCommit, string FirstTree, string SecondCommit, string ForgedTree);

    // Commit one holds f.txt as blob A ("original"); refs/replace/A names blob B ("replacement"). Commit two (HEAD, an
    // empty commit on top) is replaced by a forged commit whose tree holds f.txt as B.
    private async Task<Fixture> CreateAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture is the Unix one");
        string repository = Path.Combine(_base, "replaced");
        _ = Directory.CreateDirectory(repository);
        _ = await HostileRepository.SetUpAsync(repository, Token, "init", "--quiet", "--initial-branch=main");
        await File.WriteAllTextAsync(Path.Combine(repository, "f.txt"), Original, Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "add", "f.txt");
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-m", "one");
        string blobA = await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "HEAD:f.txt");
        string firstCommit = await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "HEAD");
        string firstTree = await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "HEAD^{tree}");

        string replacementFile = Path.Combine(_base, "replacement.txt");
        await File.WriteAllTextAsync(replacementFile, Replacement, Token);
        string blobB = await HostileRepository.SetUpAsync(repository, Token, "hash-object", "-w", "--", replacementFile);
        _ = await HostileRepository.SetUpAsync(repository, Token, "replace", blobA, blobB);

        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "--allow-empty", "-m", "two");
        string secondCommit = await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "HEAD");

        // The forged tree is built from an index with B in it, so no replace ref is involved in building it.
        _ = await HostileRepository.SetUpAsync(repository, Token, "update-index", "--cacheinfo", "100644," + blobB + ",f.txt");
        string forgedTree = await HostileRepository.SetUpAsync(repository, Token, "write-tree");
        string forged = await HostileRepository.SetUpAsync(repository, Token, "commit-tree", "-p", firstCommit, "-m", "forged", forgedTree);
        _ = await HostileRepository.SetUpAsync(repository, Token, "replace", secondCommit, forged);
        Assert.NotEqual(firstTree, forgedTree, StringComparer.Ordinal);

        return new Fixture(repository, blobA, firstCommit, firstTree, secondCommit, forgedTree);
    }

    [Fact]
    public async Task Control_PlainGitAnswersTheReplacedBlobAndCommitAsync()
    {
        Fixture fixture = await CreateAsync();

        string blob = (await HostileRepository.RunAsync(fixture.Repository, ["cat-file", "blob", fixture.BlobA], Token)).Output;
        string subject = (await HostileRepository.RunAsync(fixture.Repository, ["log", "-1", "--format=%s", fixture.SecondCommit], Token)).Output;
        string tree = (await HostileRepository.RunAsync(fixture.Repository, ["rev-parse", "HEAD^{tree}"], Token)).Output;

        Assert.Equal(Replacement, blob);
        Assert.Equal("forged\n", subject);
        Assert.Equal(fixture.ForgedTree + "\n", tree);
    }

    [Fact]
    public async Task ReadAtAnswersTheBlobsOwnContentAsync()
    {
        Fixture fixture = await CreateAsync();

        string? content = await GitChanges.ReadAtAsync(fixture.Repository, fixture.FirstCommit, "f.txt", Token);

        Assert.Equal(Original, content);
    }

    [Fact]
    public async Task RunGitCatFileAnswersTheBlobsOwnContentAsync()
    {
        Fixture fixture = await CreateAsync();

        string content = await GitChanges.RunGitAsync(fixture.Repository, ["cat-file", "blob", fixture.BlobA], hint: string.Empty, tempIndex: null, Token);

        Assert.Equal(Original, content);
    }

    [Fact]
    public async Task RunGitLogAndRevParseShowTheOriginalCommitAsync()
    {
        Fixture fixture = await CreateAsync();

        string subject = await GitChanges.RunGitAsync(fixture.Repository, ["log", "-1", "--format=%s", fixture.SecondCommit], hint: string.Empty, tempIndex: null, Token);
        string tree = await GitChanges.RunGitAsync(fixture.Repository, ["rev-parse", "HEAD^{tree}"], hint: string.Empty, tempIndex: null, Token);

        Assert.Equal("two\n", subject);
        Assert.Equal(fixture.FirstTree + "\n", tree);
    }

    [Fact]
    public async Task AnInheritedReplaceSettingInTheProcessDoesNotBringTheReplaceRefsBackAsync()
    {
        Fixture fixture = await CreateAsync();
        Environment.SetEnvironmentVariable("GIT_NO_REPLACE_OBJECTS", "0");
        Environment.SetEnvironmentVariable("GIT_REPLACE_REF_BASE", "refs/replace/");

        string? content = await GitChanges.ReadAtAsync(fixture.Repository, "HEAD", "f.txt", Token);

        Assert.Equal(Original, content);
    }
}
