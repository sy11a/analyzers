using Sy11a.Docs.Repository;
using static Sy11a.Docs.Tests.LinkTestSupport;

namespace Sy11a.Docs.Tests;

// The edges of the directory link listing (#781 review): cycles under the rules directory, the prefix of the range of a linked directory,
// links to the root, chained targets, an empty or oversized target, the bound of the spelled characters and a link blob the repository lost.
// The class runs alone: two of its tests measure the bytes the process allocates.
[Collection(ProcessStateGroup.Name)]
public sealed class DirectoryLinkEdgeCheckTests
{
    private const string RulesLink = ".claude/rules=../shared/r";
    private const int Budget = 32768;
    private const int OversizedTarget = 1 << 20;

    // The rule messages of the start set: nothing over the budget when the total is 0, else the one SYD0003 message of the total.
    private static string[] StartSetMessages(int total, params string[] largest)
        => total is 0 ? [] : [Over("AGENTS.md", total, largest)];

    // A cycle below the rules directory: a walk with no cycle check would list the file again under every turn of the cycle (up to the
    // depth of 8), and the set would be many times the size. One turn is the real listing, and the cycle adds nothing.
    [Fact]
    public async Task ALinkBackToItsOwnDirectoryUnderTheRulesDirectoryAddsNothingAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, Tracked("shared/r/x.md", Budget - 8)], [RulesLink, "shared/r/again=."]);

        outcome.AssertRuleMessages(Rule, StartSetMessages(Budget + 1, Sized("shared/r/x.md", Budget - 8), Sized("AGENTS.md", 9)));
    }

    [Fact]
    public async Task TwoDirectoriesThatLinkToEachOtherUnderTheRulesDirectoryAreListedOnceAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, Tracked("shared/r/x.md", Budget - 1008), Tracked("shared/s/y.md", 1000)], [RulesLink, "shared/r/o=../s", "shared/s/b=../r"]);

        outcome.AssertRuleMessages(Rule, StartSetMessages(Budget + 1, Sized("shared/r/x.md", Budget - 1008), Sized("shared/s/y.md", 1000), Sized("AGENTS.md", 9)));
    }

    // `.claude/rules -> ../shared/r` with the siblings r-x, r.md and r0 of the directory r: they sort around "shared/r/" and none of them is
    // below it, so only a.md counts (and it counts: one byte over the budget).
    [Fact]
    public async Task OnlyTheEntriesBelowTheLinkedDirectoryAreListedNotItsSiblingsOfTheSameNamePrefixAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, Tracked("shared/r/a.md", Budget - 8), Tracked("shared/r-x/big.md", 40000), Tracked("shared/r.md", 40000), Tracked("shared/r0/big.md", 40000)], [RulesLink]);

        outcome.AssertRuleMessages(Rule, StartSetMessages(Budget + 1, Sized("shared/r/a.md", Budget - 8), Sized("AGENTS.md", 9)));
    }

    // A link to the root of the repository lists the whole index below its name, the link itself and the links below it end as cycles. The
    // rule of the listing that names the entry file dedupes into it: the set is 33,009 bytes (ruling of the maintainer 2026-10-27, #947).
    [Theory]
    [InlineData(".claude/rules=..")]
    [InlineData(".claude/rules=../a/up", "a/up=..")]
    [InlineData(".claude/rules=../x", "x=.")]
    public async Task ALinkToTheRootOfTheRepositoryListsTheWholeIndexBelowItsNameAsync(params string[] links)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, Tracked("notes/a.md", 33000)], links);

        outcome.AssertRuleMessages(Rule, StartSetMessages(33009, Sized("notes/a.md", 33000), Sized("AGENTS.md", 9)));
    }

    [Fact]
    public async Task ALinkToTheRootAloneEndsWithoutAFindingOfItsOwnAsync()
    {
        string[] files = [Tracked("AGENTS.md", 40000)];

        using CheckedRepository without = await RepositoryChecks.CheckAsync(files);
        using CheckedRepository with = await RepositoryChecks.CheckAsync(files, ["x=.", "a/up=.."]);

        Assert.Equal(without.Run.ExitCode, with.Run.ExitCode);
        Assert.Equal(without.Results(), ResultsExcept(with, "x", "a/up"));
    }

    // Chained targets: `a -> b` with `b -> shared/r`, and `a -> v/x` with `v -> shared`, name the directory at the end of the chain.
    [Theory]
    [InlineData("shared/r/x.md", "a=b", "b=shared/r")]
    [InlineData("shared/x/x.md", "a=v/x", "v=shared")]
    public async Task ATargetThatReachesItsDirectoryThroughOtherLinksIsListedAsync(string file, params string[] chain)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, Tracked(file, 33000)], [".claude/rules=../a", .. chain]);

        outcome.AssertRuleMessages(Rule, StartSetMessages(33009, Sized(file, 33000), Sized("AGENTS.md", 9)));
    }

    // `.claude/rules` and `hops` links of the chain l0 -> l1 -> ... -> shared/r: the rules link and the hops are 8 links together at 7
    // hops, which the chain limit lets through, and 9 at 8 hops, which it does not.
    [Theory]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public async Task AChainOfLinkTargetsPastEightLinksAddsNothingAsync(int hops, bool counted)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, Tracked("shared/r/x.md", 33000)],
            [
                ".claude/rules=../l0",
                .. Enumerable.Range(0, hops - 1).Select(index => "l" + Number(index) + "=l" + Number(index + 1)),
                "l" + Number(hops - 1) + "=shared/r",
            ]);

        outcome.AssertRuleMessages(Rule, StartSetMessages(counted ? 33009 : 0, Sized("shared/r/x.md", 33000), Sized("AGENTS.md", 9)));
    }

    // An empty link target names no directory: read as the directory of the link, `.claude/rules` would list the files of `.claude`.
    [Fact]
    public async Task AnEmptyLinkTargetAddsNothingAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, Tracked(".claude/big.md", 40000)], [".claude/rules="]);

        outcome.AssertRuleMessages(Rule, StartSetMessages(0));
    }

    // The target of a link is at most 4,096 bytes (PATH_MAX). The line ends of the blob are trimmed, so the text of each case names
    // `shared/r` when it is read at all: 4,096 bytes are read, one byte more and the megabyte are not.
    [Theory]
    [InlineData(4096, true)]
    [InlineData(4097, false)]
    [InlineData(OversizedTarget, false)]
    public async Task ALinkBlobAboveTheTargetBoundIsDanglingAsync(int blobBytes, bool counted)
    {
        const string Target = "../shared/r";
        string blob = Target + new string('\n', blobBytes - Target.Length);

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, Tracked("shared/r/x.md", 33000)], [".claude/rules=" + blob]);

        outcome.AssertRuleMessages(Rule, StartSetMessages(counted ? 33009 : 0, Sized("shared/r/x.md", 33000), Sized("AGENTS.md", 9)));
    }

    // The blob of 48 MiB is read in chunks and dropped: the call allocates a small part of it, where a buffered read allocates the blob
    // twice over (the bytes and the growth of the buffer).
    [Fact]
    public async Task AnOversizedLinkBlobIsNeverHeldInMemoryAsync()
    {
        const int blobBytes = 48 * 1024 * 1024;
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(Agents);
        _ = await fixture.TrackAsAsync(Symlink, "big", "../shared/r" + new string('\n', blobBytes));
        _ = await fixture.TrackAsAsync(Symlink, "small", "../shared/r\n");
        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(fixture.Root, TestContext.Current.CancellationToken);
        List<IndexEntry> links = [.. snapshot.Entries.Where(entry => entry.IsSymlink)];

        long before = GC.GetTotalAllocatedBytes(precise: true);
        IReadOnlyList<string?> texts = await snapshot.ReadLinkTargetsAsync(links, TestContext.Current.CancellationToken);
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        Assert.Equal([null, "../shared/r\n"], texts);
        Assert.True(allocated < blobBytes / 4, "the read allocated " + Number((int)(allocated / 1024)) + " KiB for a blob of " + Number(blobBytes / 1024) + " KiB");
    }

    // Paths under the bound, characters over it: the link L has a name of 4,000 characters, and the 9,000 files of its target are 9,000
    // paths of about 4,010 characters (36 million); 8,000 of them are 32 million, under 32 Mi.
    [Theory]
    [InlineData(8000, false)]
    [InlineData(9000, true)]
    public async Task TheListingStopsPastTheCharacterBoundWithFewPathsAsync(int files, bool stops)
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string file = await fixture.WriteBlobAsync("x\n");
        string link = await fixture.WriteBlobAsync(string.Concat(Enumerable.Repeat("../", 39)) + "d");
        string longName = string.Concat(Enumerable.Repeat(new string('n', 99) + "/", 39)) + "L";
        await fixture.TrackIndexEntriesAsync(
            Enumerable.Range(0, files).Select(index => (Regular, file, "d/f" + Number(index) + ".dat")).Append((Symlink, link, longName)));

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root).WaitAsync(CheckTimeBound, TimeProvider.System, TestContext.Current.CancellationToken);

        AssertStopped(run, stops);
    }

    // A link blob that the index names and the repository lost is a broken repository: the SY-GIT tool problem, not a dangling link.
    [Fact]
    public async Task ALinkBlobTheRepositoryLostIsAGitFailureAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(Agents, Tracked("shared/r/x.md", 100));
        string id = await fixture.TrackAsAsync(Symlink, ".claude/rules", "../shared/r");
        System.IO.File.Delete(System.IO.Path.Combine(fixture.Root, ".git", "objects", id[..2], id[2..]));

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root);

        run.AssertFailed("SY-GIT", id);
        run.AssertErrorSarif("SY-GIT");
    }

    // The links of one blob: 100,000 symlinks over one 4,096-byte blob are one blob read, so the run ends without SY-LINKS and the read
    // allocates a small part of the 800 MB that a text per link would take.
    [Fact]
    public async Task ManyLinksOverOneBlobAreReadOnceAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(Agents);
        string blob = await fixture.WriteBlobAsync(PaddedTarget("missing", RepositorySnapshot.MaxLinkTargetBytes));
        await fixture.TrackIndexEntriesAsync(Enumerable.Range(0, Bound).Select(index => (Symlink, blob, "l/s" + Number(index))));

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root).WaitAsync(CheckTimeBound, TimeProvider.System, TestContext.Current.CancellationToken);
        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(fixture.Root, TestContext.Current.CancellationToken);
        List<IndexEntry> links = [.. snapshot.Entries.Where(entry => entry.IsSymlink)];
        long before = GC.GetTotalAllocatedBytes(precise: true);
        IReadOnlyList<string?> texts = await snapshot.ReadLinkTargetsAsync(links, TestContext.Current.CancellationToken);
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        AssertStopped(run, stops: false);
        Assert.Equal(Bound, texts.Count);
        Assert.True(allocated < 256L * 1024 * 1024, "the read allocated " + Number((int)(allocated / 1024)) + " KiB for 100,000 links of one blob");
    }

    // Distinct link blobs: every 4,096-byte target of its own is read, and the unique blobs together are bound by 32 Mi bytes
    // (8,192 of them are exactly the bound, one more is past it): the SY-LINKS tool problem, naming the bound.
    [Theory]
    [InlineData(8192, false)]
    [InlineData(8193, true)]
    public async Task DistinctLinkBlobsPastTheByteBoundStopTheRunAsync(int blobs, bool stops)
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(Agents);
        List<string> ids = await WriteBlobsAsync(fixture, Enumerable.Range(0, blobs).Select(index => PaddedTarget("m" + Number(index), RepositorySnapshot.MaxLinkTargetBytes)));
        await fixture.TrackIndexEntriesAsync(ids.Select((id, index) => (Symlink, id, "l/s" + Number(index))));

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root).WaitAsync(CheckTimeBound, TimeProvider.System, TestContext.Current.CancellationToken);

        if (!stops)
        {
            Assert.DoesNotContain("SY-LINKS", run.Output + run.Error, StringComparison.Ordinal);
            Assert.NotEqual(2, run.ExitCode);
            return;
        }

        run.AssertFailed("SY-LINKS", "33,554,432");
        run.AssertErrorSarif("SY-LINKS");
    }

    // A link to a file whose target blob is above the bound is dangling for the readers as well: SYD0001 names the oversized target, where
    // a target at the bound is read (and judged by its text: it is not exactly AGENTS.md).
    [Theory]
    [InlineData(4096, "is a symlink to 'AGENTS.md")]
    [InlineData(4097, "is a symlink whose target is longer than 4,096 bytes or is no blob: the target must be exactly AGENTS.md")]
    public async Task AFileReachedThroughAnOversizedLinkIsDanglingForTheReadersAsync(int blobBytes, string message)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents], ["CLAUDE.md=" + PaddedTarget("AGENTS.md", blobBytes)]);

        outcome.Run.AssertExit(1);
        Assert.Contains("SYD0001 CLAUDE.md 1", outcome.Results(), StringComparer.Ordinal);
        Assert.Contains(message, outcome.Run.Output, StringComparison.Ordinal);
        Assert.Equal(blobBytes > RepositorySnapshot.MaxLinkTargetBytes, outcome.Run.Output.Contains("longer than 4,096 bytes", StringComparison.Ordinal));
    }

    private static string PaddedTarget(string target, int bytes) => target + new string('\n', bytes - target.Length);

    // The blobs of the texts, written by a few git calls (hash-object takes many files at once) in the order of the texts.
    private static async Task<List<string>> WriteBlobsAsync(GitFixture fixture, IEnumerable<string> texts)
    {
        string directory = System.IO.Path.Combine(fixture.Root, ".git", "blob-sources");
        _ = Directory.CreateDirectory(directory);
        List<string> ids = [];
        foreach (string[] batch in texts.Select((text, index) =>
        {
            string file = System.IO.Path.Combine(directory, Number(index));
            System.IO.File.WriteAllText(file, text);
            return file;
        }).Chunk(500))
        {
            string output = await fixture.GitAsync(["hash-object", "-w", "--no-filters", .. batch]);
            ids.AddRange(output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }

        return ids;
    }
}
