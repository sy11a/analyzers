using Sy11a.Docs.Rules;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The closures of one run (#745): each entry file is resolved once, and every later read gives the result of the run.
/// </summary>
public sealed class ImportClosuresTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EachEntryHasItsOwnResultAndARepeatReadGivesTheSameInstanceAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=@a.md\n", "a.md=# A\n", "docs/AGENTS.md=@b.md\n", "docs/b.md=# B\n");
        ImportClosures closures = new(await fixture.SnapshotAsync());

        ImportClosureResult root = await closures.ForAsync("AGENTS.md", Token);
        ImportClosureResult docs = await closures.ForAsync("docs/AGENTS.md", Token);

        Assert.NotSame(root, docs);
        Assert.Equal(["AGENTS.md", "a.md"], root.Files);
        Assert.Empty(root.Findings);
        Assert.Equal(["docs/AGENTS.md", "docs/b.md"], docs.Files);
        Assert.Empty(docs.Findings);
        Assert.Same(root, await closures.ForAsync("AGENTS.md", Token));
        Assert.Same(docs, await closures.ForAsync("docs/AGENTS.md", Token));
    }

    [Fact]
    public async Task EachFileHasTheNameItIsLoadedByAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=@alt/a.md\n@docs/b.md\n", "shared/a.md=# A\n", "docs/b.md=# B\n");
        _ = await fixture.TrackAsAsync("120000", "alt", "shared");
        ImportClosures closures = new(await fixture.SnapshotAsync());

        ImportClosureResult result = await closures.ForAsync("AGENTS.md", Token);

        Assert.Equal(["AGENTS.md", "shared/a.md", "docs/b.md"], result.Files);
        Assert.Equal(["AGENTS.md", "alt/a.md", "docs/b.md"], result.Names);
        Assert.Equal(result.Files.Count, result.Names.Count);
    }

    [Fact]
    public async Task ALinkedEntryIsLoadedUnderItsLinkedNameAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("shared/CLAUDE.md=@b.md\n", "shared/b.md=# B\n");
        _ = await fixture.TrackAsAsync("120000", "dir", "shared");
        ImportClosures closures = new(await fixture.SnapshotAsync());

        ImportClosureResult result = await closures.ForAsync("dir/CLAUDE.md", Token);

        Assert.Equal(["shared/CLAUDE.md", "shared/b.md"], result.Files);
        // The import is resolved against the real directory of the entry, so its spelled path is no linked path. This is the behaviour the
        // ruling of #947 keeps: Claude Code 2.1.311 resolves the `@` imports against the real path's directory, and the pin stands as it is.
        Assert.Equal(["dir/CLAUDE.md", "shared/b.md"], result.Names);
    }

    [Fact]
    public async Task TheEntryKeyIsOrdinalAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=# A\n", "agents.md=# a\n");
        ImportClosures closures = new(await fixture.SnapshotAsync());

        Assert.NotSame(await closures.ForAsync("AGENTS.md", Token), await closures.ForAsync("agents.md", Token));
    }

    [Fact]
    public void TheConstructorRefusesNull()
        => Assert.Throws<ArgumentNullException>(() => new ImportClosures(null!));

    [Fact]
    public async Task ForAsyncRefusesANullEntryAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=# A\n");
        ImportClosures closures = new(await fixture.SnapshotAsync());

        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await closures.ForAsync(null!, Token));
    }
}
