using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The link-safe creation of a directory of the tree (#794): the walk before, the segments one at a time, the walk after, and the places
/// the walk does not apply to. Real file system.
/// </summary>
public sealed class TreeDirectoryTests
{
    [Fact]
    public void AFreshPathIsCreatedSegmentBySegment()
    {
        using TempDirectory root = new();
        string directory = root.Combine("artifacts", "sy11a-test", "run");

        TreeWriteRefusal? refusal = TreeDirectory.Create(directory, root.Path);

        Assert.Null(refusal);
        Assert.True(Directory.Exists(directory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
    }

    [Fact]
    public void ADirectoryThatIsThereIsLeftAsItIs()
    {
        using TempDirectory root = new();
        string kept = root.WriteFile(Path.Combine("artifacts", "kept.txt"), "kept");

        TreeWriteRefusal? refusal = TreeDirectory.Create(root.Combine("artifacts"), root.Path);

        Assert.Null(refusal);
        Assert.Equal("kept", File.ReadAllText(kept));
    }

    [Theory]
    [InlineData("dir-link {R}/artifacts -> {O}")]
    [InlineData("mkdir {R}/artifacts; dir-link {R}/artifacts/tool -> {O}")]
    [InlineData("mkdir {R}/artifacts/tool; dir-link {R}/artifacts/tool/run -> {O}")]
    public void ALinkOnTheWayOrAtTheTargetIsRefusedAndNothingIsCreatedThroughIt(string scenario)
    {
        using LinkLab lab = LinkLab.With(scenario);

        TreeWriteRefusal? refusal = TreeDirectory.Create(lab.Resolve("{R}/artifacts/tool/run/deeper"), lab.Resolve("{R}"));

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.LinkReason, refusal.Reason, StringComparison.Ordinal);
        lab.AssertOutsideUntouched();
    }

    [Fact]
    public void AFileWhereADirectoryShouldBeIsADirectoryRefusalAndTheFileIsKept()
    {
        using TempDirectory root = new();
        string artifacts = root.WriteFile("artifacts", "I am a file");

        TreeWriteRefusal? refusal = TreeDirectory.Create(root.Combine("artifacts", "sy11a-test"), root.Path);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.DirectoryReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Equal("I am a file", File.ReadAllText(artifacts));
        Assert.False(Directory.Exists(artifacts));
    }

    [Fact]
    public void APathOutsideTheRootIsCreatedWithoutALinkCheckEvenThroughALink()
    {
        using LinkLab lab = LinkLab.With("dir-link {H}/out -> {O}");
        string directory = lab.Resolve("{H}/out/x/y");

        TreeWriteRefusal? refusal = TreeDirectory.Create(directory, lab.Resolve("{R}"));

        Assert.Null(refusal);
        Assert.True(Directory.Exists(directory));
        Assert.True(Directory.Exists(lab.Resolve("{O}/x/y")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(lab.Resolve("{R}")));
    }
}
