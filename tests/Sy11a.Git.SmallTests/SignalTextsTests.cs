using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// <see cref="SignalTexts"/> reads each text once per run: one cache per revision, and a read that fails is not kept (0010 R-052, #801).
/// </summary>
public sealed class SignalTextsTests
{
    private const string Path = "policy/a.globalconfig";

    private const string BaseSha = "base";

    private const string HeadSha = "head";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static FakeGitReader Reader()
    {
        return new FakeGitReader
        {
            Files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HeadSha + ":" + Path] = "head text",
                [BaseSha + ":" + Path] = "base text",
            },
        };
    }

    private static SignalTexts Texts(IGitReader git, params string[] headPaths)
        => new(git, BaseSha, HeadSha, new HashSet<string>(headPaths, StringComparer.Ordinal));

    private static async Task<string?> ReadAsync(SignalTexts texts, bool atHead)
        => atHead ? await texts.TextAsync(SignalSide.Head, Path, Token) : await texts.TextAsync(SignalSide.Base, Path, Token);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_path_read_twice_at_a_revision_is_read_onceAsync(bool atHead)
    {
        FakeGitReader git = Reader();
        SignalTexts texts = Texts(git, Path);
        string sha = atHead ? HeadSha : BaseSha;

        string?[] both = [await ReadAsync(texts, atHead), await ReadAsync(texts, atHead)];

        Assert.All(both, text => Assert.Equal(sha + " text", text));
        Assert.Equal(["read:" + sha + ":" + Path], git.Reads);
    }

    [Fact]
    public async Task The_head_and_the_base_of_one_path_are_two_readsAsync()
    {
        FakeGitReader git = Reader();
        SignalTexts texts = Texts(git, Path);

        string?[] both = [await ReadAsync(texts, atHead: true), await ReadAsync(texts, atHead: false)];

        Assert.Equal(["head text", "base text"], both);
        Assert.Equal(["read:" + HeadSha + ":" + Path, "read:" + BaseSha + ":" + Path], git.Reads);
    }

    [Fact]
    public async Task A_missing_file_is_kept_as_null_and_read_onceAsync()
    {
        FakeGitReader git = new();
        SignalTexts texts = Texts(git);

        Assert.Null(await texts.TextAsync(SignalSide.Head, Path, Token));
        Assert.Null(await texts.TextAsync(SignalSide.Head, Path, Token));
        _ = Assert.Single(git.Reads);
    }

    [Fact]
    public void HeadHas_answers_from_the_head_paths_without_reading()
    {
        FakeGitReader git = Reader();
        SignalTexts texts = Texts(git, Path);

        Assert.True(texts.HeadHas(Path));
        Assert.False(texts.HeadHas("policy/other.globalconfig"));
        Assert.Empty(git.Reads);
    }

    [Fact]
    public async Task A_read_that_throws_is_not_kept_and_the_next_call_reads_againAsync()
    {
        FakeGitReader git = new() { ReadFailsWith = "boom" };
        SignalTexts texts = Texts(git, Path);

        _ = await Assert.ThrowsAsync<GitReadException>(async () => await texts.TextAsync(SignalSide.Head, Path, Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await texts.TextAsync(SignalSide.Head, Path, Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await texts.TextAsync(SignalSide.Base, Path, Token));
        _ = await Assert.ThrowsAsync<GitReadException>(async () => await texts.TextAsync(SignalSide.Base, Path, Token));

        Assert.Equal(
            [
                "read:" + HeadSha + ":" + Path,
                "read:" + HeadSha + ":" + Path,
                "read:" + BaseSha + ":" + Path,
                "read:" + BaseSha + ":" + Path,
            ],
            git.Reads);
    }
}
