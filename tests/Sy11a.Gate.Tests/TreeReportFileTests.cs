using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The link-safe write of a report file (#794): the walk before anything is created, the directories one segment at a time, the write by
/// rename, the no-replace mode of `sy11a-arch init` (#880), and the refusals the gates turn into their SY-WORKSPACE report. Real file system.
/// </summary>
public sealed class TreeReportFileTests
{
    private static readonly byte[] _content = Encoding.UTF8.GetBytes("{\"report\":true}");

    private static readonly Action<Stream> _write = stream => stream.Write(_content);

    private static void AssertRefusedAs(TreeWriteRefusal? refusal, string reasonStart)
    {
        Assert.NotNull(refusal);
        Assert.StartsWith(reasonStart, refusal.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AFreshTreeGetsItsDirectoriesAndTheReportAndNoTempFile()
    {
        using TempDirectory root = new();
        string output = root.Combine("artifacts", "x", "y", "report.sarif");

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, root.Path, _write);

        Assert.Null(refusal);
        Assert.Equal(_content, File.ReadAllBytes(output));
        Assert.Equal(["report.sarif"], Directory.EnumerateFileSystemEntries(root.Combine("artifacts", "x", "y")).Select(entry => Path.GetFileName(entry)), StringComparer.Ordinal);
        Assert.Equal(["x"], Directory.EnumerateFileSystemEntries(root.Combine("artifacts")).Select(entry => Path.GetFileName(entry)), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("dir-link {R}/artifacts -> {O}")]
    [InlineData("dir-link {R}/artifacts/tool -> {O}")]
    [InlineData("file-link {R}/artifacts/tool/report.sarif -> {O}/victim.txt")]
    public void ALinkOnThePathInTheTreeIsALinkRefusalAndNothingIsWrittenOutside(string scenario)
    {
        using LinkLab lab = LinkLab.With(scenario);
        string output = lab.Resolve("{R}/artifacts/tool/report.sarif");

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, lab.Resolve("{R}"), _write);

        AssertRefusedAs(refusal, TreeWriteMessages.LinkReason);
        lab.AssertOutsideUntouched();
    }

    [Fact]
    public void ALinkOnThePathIsRefusedBeforeAnythingIsCreatedUnderTheRoot()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts/tool -> {O}");

        TreeWriteRefusal? refusal = TreeReportFile.Write(lab.Resolve("{R}/artifacts/tool/report.sarif"), lab.Resolve("{R}"), _write);

        AssertRefusedAs(refusal, TreeWriteMessages.LinkReason);
        Assert.Empty(Directory.EnumerateFiles(lab.Resolve("{R}/artifacts")));
    }

    [Fact]
    public void AFileNamedArtifactsIsADirectoryRefusal()
    {
        using TempDirectory root = new();
        string artifacts = root.WriteFile("artifacts", "I am a file, not a directory");

        TreeWriteRefusal? refusal = TreeReportFile.Write(root.Combine("artifacts", "x", "report.sarif"), root.Path, _write);

        AssertRefusedAs(refusal, TreeWriteMessages.DirectoryReason);
        Assert.Equal("I am a file, not a directory", File.ReadAllText(artifacts));
    }

    [Fact]
    public void AReadOnlyRootThatCannotHoldTheDirectoryIsADirectoryRefusal()
    {
        SkipUnlessModesCanDeny();
        using TempDirectory root = new();
        SetMode(root.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            TreeWriteRefusal? refusal = TreeReportFile.Write(root.Combine("artifacts", "report.sarif"), root.Path, _write);

            AssertRefusedAs(refusal, TreeWriteMessages.DirectoryReason);
        }
        finally
        {
            SetMode(root.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Fact]
    public void AReadOnlyDirectoryThatCannotHoldTheReportIsAWriteRefusal()
    {
        SkipUnlessModesCanDeny();
        using TempDirectory root = new();
        string directory = root.Combine("artifacts");
        _ = Directory.CreateDirectory(directory);
        SetMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            TreeWriteRefusal? refusal = TreeReportFile.Write(Path.Combine(directory, "report.sarif"), root.Path, _write);

            AssertRefusedAs(refusal, TreeWriteMessages.WriteReason);
        }
        finally
        {
            SetMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
    }

    [Fact]
    public void AWriteThatThrowsAnIoErrorIsAWriteRefusalAndLeavesNoTempFile()
    {
        using TempDirectory root = new();
        string output = root.Combine("artifacts", "report.sarif");

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, root.Path, stream =>
        {
            stream.Write(_content);
            throw new IOException("the disk is gone");
        });

        AssertRefusedAs(refusal, TreeWriteMessages.WriteReason);
        Assert.NotNull(refusal);
        Assert.Contains("the disk is gone", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Combine("artifacts")));
    }

    [Fact]
    public void AnOutputOutsideTheRootThroughALinkOutsideTheTreeIsWritten()
    {
        using LinkLab lab = LinkLab.With("dir-link {H}/out -> {O}");
        string output = lab.Resolve("{H}/out/report.sarif");

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, lab.Resolve("{R}"), _write);

        Assert.Null(refusal);
        Assert.Equal(_content, File.ReadAllBytes(lab.Resolve("{O}/report.sarif")));
    }

    [Fact]
    public void AnExistingTargetFileIsReplaced()
    {
        using TempDirectory root = new();
        string output = root.WriteFile(Path.Combine("artifacts", "report.sarif"), "OLD CONTENT");

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, root.Path, _write);

        Assert.Null(refusal);
        Assert.Equal(_content, File.ReadAllBytes(output));
        Assert.Equal(["report.sarif"], Directory.EnumerateFileSystemEntries(root.Combine("artifacts")).Select(entry => Path.GetFileName(entry)), StringComparer.Ordinal);
    }

    // The no-replace mode (#880 review): a target somebody planted while the
    // run was drafting is refused, and the bytes it holds are left as they
    // were — the move onto the target is a no-replace one.
    [Fact]
    public void ANoReplaceWriteOntoATargetThatExistsIsRefusedAndTheTargetIsUntouched()
    {
        using TempDirectory root = new();
        string output = root.WriteFile(Path.Combine("artifacts", "report.sarif"), "OLD CONTENT");

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, root.Path, _write, overwrite: false);

        AssertRefusedAs(refusal, TreeWriteMessages.ExistsReason);
        Assert.Equal("OLD CONTENT", File.ReadAllText(output));
        Assert.Equal(["report.sarif"], Directory.EnumerateFileSystemEntries(root.Combine("artifacts")).Select(entry => Path.GetFileName(entry)), StringComparer.Ordinal);
    }

    // The target is a directory: the no-replace write refuses it and leaves
    // no temp file next to it.
    [Fact]
    public void ANoReplaceWriteOntoADirectoryIsRefusedAndLeavesNoTempFile()
    {
        using TempDirectory root = new();
        string output = root.Combine("artifacts", "report.sarif");
        Directory.CreateDirectory(output);

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, root.Path, _write, overwrite: false);

        Assert.NotNull(refusal);
        Assert.True(Directory.Exists(output));
        Assert.Equal(["report.sarif"], Directory.EnumerateFileSystemEntries(root.Combine("artifacts")).Select(entry => Path.GetFileName(entry)), StringComparer.Ordinal);
    }

    [Fact]
    public void ANoReplaceWriteOntoAMissingTargetWritesTheReport()
    {
        using TempDirectory root = new();
        string output = root.Combine("artifacts", "report.sarif");

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, root.Path, _write, overwrite: false);

        Assert.Null(refusal);
        Assert.Equal(_content, File.ReadAllBytes(output));
    }

    private static void SetMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, mode);
    }

    private static void SkipUnlessModesCanDeny()
        => Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "file modes do not deny the owner here (Windows or a privileged user)");
}
