using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The rules one tree listing is held to before anything walks it (issue #975, review 1.4 item 5): the character cap of one path and
/// the depth cap of one path. Every walk of a listing that takes the prefixes of a path - the directories the tracked paths make,
/// the ancestors of a project - allocates every prefix of every path, so a listing of long deep paths turns megabytes of listing
/// into gigabytes of prefixes: the caps are what stops it, and the refusal names the limit that broke. Pure: no git runs.
/// </summary>
public sealed class TreeListingRulesTests
{
    // The object id of an entry that is never read: the rules look at the path of an entry and at nothing else.
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    // The subject of the listing the rules are asked about: the rules take the subject from the caller, so the message of the
    // refusal names the listing the reader is about.
    private const string Subject = "the listing";

    private static GitTreeEntry Blob(string path) => new("100644", GitTreeEntryType.Blob, Oid, 10, path);

    // One path of one segment of the given number of characters.
    private static string PathOfLength(int length) => new('x', length);

    // One path of the given number of segments, each of them one character: the path is short enough for the character cap and
    // deep enough for the depth cap, so the two caps are pinned apart.
    private static string PathOfSegments(int segments) => string.Join('/', Enumerable.Repeat("a", segments));

    // What the rules say about one path: the message of the refusal, or null when the path is within the caps.
    private static string? RefusalOf(string path) => TreeListingRules.HostilePathOf([Blob(path)], Subject);

    [Fact]
    public void HostilePathOf_APathOf4097Characters_IsRefusedWithTheSubjectAndTheCap()
    {
        string? refusal = RefusalOf(PathOfLength(4097));

        Assert.NotNull(refusal);
        Assert.StartsWith("the listing lists a path of 4097 characters", refusal, StringComparison.Ordinal);
        Assert.Contains("past the cap of 4096", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void HostilePathOf_APathOf129Segments_IsRefusedWithTheDepthAndTheCap()
    {
        // The whole message of the depth: the number of segments, the cap they are past and the path itself.
        string path = PathOfSegments(129);

        string? refusal = RefusalOf(path);

        Assert.NotNull(refusal);
        Assert.Equal("the listing lists a path 129 segments deep, past the cap of 128: '" + path + "'", refusal);
    }

    [Fact]
    public void HostilePathOf_APathOf4096CharactersAndAPathOf128Segments_AreWithinTheCaps()
    {
        // A listing whose paths sit exactly on the caps is not refused: the caps bound what a path may be, and a path of the
        // cap's own length is within it.
        IReadOnlyList<GitTreeEntry> entries = [Blob("README.md"), Blob(PathOfLength(4096)), Blob(PathOfSegments(128))];

        Assert.Null(TreeListingRules.HostilePathOf(entries, Subject));
    }

    [Fact]
    public void HostilePathOf_AListingWithoutAPath_IsNoProblem()
        => Assert.Null(TreeListingRules.HostilePathOf([], Subject));

    [Fact]
    public void HostilePathOf_TheSubjectIsTheOneTheCallerGave()
    {
        // The one rule is shared by the readers of a listing, and each of them names the listing its message is about: the
        // subject is the caller's word, not the rule's.
        string? refusal = TreeListingRules.HostilePathOf([Blob(PathOfLength(4097))], "the commit's tree");

        Assert.NotNull(refusal);
        Assert.StartsWith("the commit's tree lists a path of 4097 characters", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void HostilePathOf_TheFirstHostilePathIsTheOneNamed()
    {
        IReadOnlyList<GitTreeEntry> entries = [Blob("README.md"), Blob(PathOfLength(4097)), Blob(PathOfSegments(129))];

        string? refusal = TreeListingRules.HostilePathOf(entries, Subject);

        Assert.NotNull(refusal);
        Assert.Contains("4097 characters", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("segments deep", refusal, StringComparison.Ordinal);
    }
}
