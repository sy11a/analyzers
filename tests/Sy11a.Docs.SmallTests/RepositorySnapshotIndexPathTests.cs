using Sy11a.Docs.Repository;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The paths of the git index the read may follow onto the disk (#827, case 0009): every entry of a hand-made .git/index — the
/// empty path (a name git prints as './'), a rooted path, a '.' or '..' segment, an empty segment, a backslash or a colon, and a
/// reserved device name of Win32 with its extension, trailing-dot and console-buffer forms — is read from the blob the index
/// names, and a legal name beside them from the working tree.
/// </summary>
[Collection(OwnershipSeamGroup.Name)]
public sealed class RepositorySnapshotIndexPathTests(IndexPathRepository repository) : IClassFixture<IndexPathRepository>
{
    // The path of an index entry and whether the read may follow it onto the disk: true reads the working tree, false reads the
    // blob the index names.
    public static TheoryData<string, bool> Paths { get; } = [.. IndexPathRepository.Rows.Select(row => (row.Path, row.WorkingTree))];

    // The disk holds a file of its own at every path where a file of that name can live, and the blob holds a text of its own as
    // well, so the text of the answer names the side the read took: a read that wrongly follows a refused path answers with the
    // text of the disk, and one that wrongly refuses a legal path answers with the text of the blob.
    [Theory]
    [MemberData(nameof(Paths))]
    public async Task AnEntryIsReadFromTheWorkingTreeOnlyForAPathTheGateMayFollowAsync(string path, bool workingTree)
    {
        Assert.True(repository.Snapshot.TryGetEntry(path, out IndexEntry? entry), path);

        string text = await repository.Snapshot.ReadTextAsync(entry, TestContext.Current.CancellationToken);

        Assert.Equal(workingTree ? IndexPathRepository.DiskText(path) : IndexPathRepository.IndexPathText(path), text);
    }
}
