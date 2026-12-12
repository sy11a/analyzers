using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

public sealed class LsTreeEntryTests
{
    private const string Sha = "0123456789abcdef0123456789ABCDEF01234567";

    [Fact]
    public void ReadType_BlobEntryForTheAskedPath_IsBlob()
        => Assert.Equal(LsTreeType.Blob, LsTreeEntry.ReadType($"100644 blob {Sha}\tsrc/a.txt", "src/a.txt"));

    [Fact]
    public void ReadType_TreeEntryForTheAskedPath_IsTree()
        => Assert.Equal(LsTreeType.Tree, LsTreeEntry.ReadType($"040000 tree {Sha}\tsrc", "src"));

    [Fact]
    public void ReadType_CommitEntryForTheAskedPath_IsCommit()
        => Assert.Equal(LsTreeType.Commit, LsTreeEntry.ReadType($"160000 commit {Sha}\tlib", "lib"));

    [Fact]
    public void ReadType_PathThatHoldsATab_StillReadsTheType()
        => Assert.Equal(LsTreeType.Blob, LsTreeEntry.ReadType($"100644 blob {Sha}\tsrc/a\tb.txt", "src/a\tb.txt"));

    [Fact]
    public void ReadType_PathThatHoldsASpace_StillReadsTheType()
        => Assert.Equal(LsTreeType.Blob, LsTreeEntry.ReadType($"100644 blob {Sha}\tsrc/my file.txt", "src/my file.txt"));

    [Fact]
    public void ReadType_EmptyPathFieldAndEmptyAskedPath_ReadsTheType()
        => Assert.Equal(LsTreeType.Blob, LsTreeEntry.ReadType($"100644 blob {Sha}\t", string.Empty));

    [Theory]
    [InlineData($"100644 symlink {Sha}\tsrc/a.txt", "src/a.txt")]
    [InlineData($"100644 Blob {Sha}\tsrc/a.txt", "src/a.txt")]
    [InlineData($"100644\tblob\t{Sha}\tsrc/a.txt", "src/a.txt")]
    [InlineData("", "")]
    [InlineData($" blob {Sha}\tsrc/a.txt", "src/a.txt")]
    [InlineData("100644 blob\tsrc/a.txt", "src/a.txt")]
    [InlineData($"100644 blob {Sha}", "src/a.txt")]
    [InlineData($"100644 blob {Sha} src/a.txt", "src/a.txt")]
    [InlineData("100644 blob \tsrc/a.txt", "src/a.txt")]
    [InlineData($"10064x blob {Sha}\tsrc/a.txt", "src/a.txt")]
    [InlineData($"-100644 blob {Sha}\tsrc/a.txt", "src/a.txt")]
    [InlineData("100644 blob 0123456789abcdefg123456789abcdef01234567\tsrc/a.txt", "src/a.txt")]
    [InlineData($"100644 blob {Sha}x\tsrc/a.txt", "src/a.txt")]
    [InlineData($"100644 blob {Sha}\tsrc/b.txt", "src/a.txt")]
    [InlineData($"100644 blob {Sha}\tsrc/a.txt", "src/a.TXT")]
    [InlineData($"100644 blob {Sha}\tsrc/a.txt", "./src/a.txt")]
    [InlineData($"040000 tree {Sha}\tsrc", "src/")]
    [InlineData($"100644 blob {Sha}\tsrc/a.txt", "src/")]
    [InlineData($"040000 tree {Sha}\tsrc/", "src")]
    [InlineData($"100644 blob {Sha}\tsrc/a\tb.txt", "src/a")]
    [InlineData($"100644 blob {Sha}\tsrc/a\tb.txt", "b.txt")]
    [InlineData($"100644 blob {Sha}\t", "src/a.txt")]
    [InlineData($"100644 blob {Sha}\tsrc/a.txt", "")]
    [InlineData($"100644 symlink {Sha}\tsrc/a\tb.txt", "src/a\tb.txt")]
    public void ReadType_MalformedOrForeignEntry_IsUnknown(string entry, string path)
        => Assert.Equal(LsTreeType.Unknown, LsTreeEntry.ReadType(entry, path));
}
