using Sy11a.Arch.Cli;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The manifest write of the debt command through the shared link-safe write (#874, #880): a temp file in the same directory moved over
/// the target, the BOM of the original, no temp file left behind, and a target that cannot hold the file as the shared refusal.
/// </summary>
public sealed class DebtManifestWriterTests
{
    private static readonly byte[] _bom = [0xEF, 0xBB, 0xBF];

    [Fact]
    public void Write_CreatesTheFileAndLeavesNoTempFile()
    {
        using TempDirectory directory = new();
        string path = directory.Combine("architecture.yaml");

        Assert.Null(DebtManifestWriter.Write(path, "version: 1\n", hasBom: false, directory.Path));

        Assert.Equal("version: 1\n", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public void Write_OverwritesAnExistingFile()
    {
        using TempDirectory directory = new();
        string path = directory.WriteFile("architecture.yaml", "old\n");

        Assert.Null(DebtManifestWriter.Write(path, "new\n", hasBom: false, directory.Path));

        Assert.Equal("new\n", File.ReadAllText(path));
        _ = Assert.Single(Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public void Write_PutsTheBomBackOnlyWhenTheOriginalHadOne()
    {
        using TempDirectory directory = new();
        string withBom = directory.Combine("with.yaml");
        string withoutBom = directory.Combine("without.yaml");

        Assert.Null(DebtManifestWriter.Write(withBom, "a\n", hasBom: true, directory.Path));
        Assert.Null(DebtManifestWriter.Write(withoutBom, "a\n", hasBom: false, directory.Path));

        byte[] body = System.Text.Encoding.UTF8.GetBytes("a\n");
        byte[] expectedWithBom = [.. _bom, .. body];
        Assert.Equal(expectedWithBom, File.ReadAllBytes(withBom));
        Assert.Equal(body, File.ReadAllBytes(withoutBom));
    }

    // A target that cannot hold the file - a directory stands where the
    // manifest belongs - is the shared refusal, not a thrown exception, and
    // the temp file of the failed write is gone.
    [Fact]
    public void Write_ATargetThatIsADirectoryIsTheSharedRefusalAndLeavesNoTempFile()
    {
        using TempDirectory directory = new();
        string path = directory.Combine("architecture.yaml");
        _ = Directory.CreateDirectory(path);

        TreeWriteRefusal? refusal = DebtManifestWriter.Write(path, "x\n", hasBom: false, directory.Path);

        Assert.NotNull(refusal);
        Assert.Equal([path], Directory.GetFileSystemEntries(directory.Path));
        Assert.True(Directory.Exists(path));
    }
}
