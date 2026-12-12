using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The no-replace move of TreeReportFile's refuse-to-clobber mode (#880, #1044): one atomic renameat2 with
/// RENAME_NOREPLACE on Linux, so whatever stands at the target — a file, a FIFO, a dangling link, a directory — is
/// refused and left as it was, and never a check of the target followed by a rename. Real file system.
/// </summary>
public sealed class NoReplaceMoveTests
{
    private static string[] Names(string directory)
        => [.. Directory.EnumerateFileSystemEntries(directory).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];

    [Fact]
    public void AMoveOntoAFreeNameMovesTheFileAndLeavesNoSource()
    {
        using TempDirectory root = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = root.Combine("report.json");

        TreeWriteRefusal? refusal = NoReplaceMove.Move(source, target);

        Assert.Null(refusal);
        Assert.Equal("NEW", File.ReadAllText(target));
        Assert.Equal(["report.json"], Names(root.Path));
    }

    [Fact]
    public void AMoveOntoAStandingFileIsTheExistsRefusalAndBothFilesAreUntouched()
    {
        using TempDirectory root = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = root.WriteFile("report.json", "OLD");

        TreeWriteRefusal? refusal = NoReplaceMove.Move(source, target);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.ExistsReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Equal("OLD", File.ReadAllText(target));
        Assert.Equal("NEW", File.ReadAllText(source));
    }

    // A FIFO at the target: the move refuses it by its name alone and never opens it, so the row returns at all.
    [Fact]
    public void AMoveOntoAFifoIsTheExistsRefusalAndTheFifoStays()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a FIFO is made here with libc's mkfifo");
        using TempDirectory root = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = root.Combine("report.json");
        SpecialFiles.Fifo(target);

        TreeWriteRefusal? refusal = NoReplaceMove.Move(source, target);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.ExistsReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Equal("a FIFO", UnixStat.KindWord(UnixStat.TryLStat(target)!.Value.Mode));
        Assert.Equal(["report.json", "report.json.tmp"], Names(root.Path));
    }

    // A dangling link at the target: the link entry stands, so the move refuses it — the BCL's existence check
    // (File.Exists follows the link and finds nothing) is not what decides, the kernel's EEXIST is.
    [Fact]
    public void AMoveOntoADanglingLinkIsTheExistsRefusalAndTheLinkStays()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the atomic no-replace move is Linux's");
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = root.Combine("report.json");
        string missing = outside.Combine("no-such-file");
        TestLinks.FileLink(target, missing);

        TreeWriteRefusal? refusal = NoReplaceMove.Move(source, target);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.ExistsReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Equal(missing, new FileInfo(target).LinkTarget);
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public void AMoveOntoADirectoryIsTheExistsRefusalAndTheDirectoryStays()
    {
        using TempDirectory root = new();
        string source = root.WriteFile("report.json.tmp", "NEW");
        string target = Directory.CreateDirectory(root.Combine("report.json")).FullName;

        TreeWriteRefusal? refusal = NoReplaceMove.Move(source, target);

        Assert.NotNull(refusal);
        Assert.True(Directory.Exists(target));
        Assert.Equal("NEW", File.ReadAllText(source));
    }

    // Through the report write: a no-replace write onto a FIFO planted at the target is refused with the shared
    // wording, the FIFO stays, and no temp file is left beside it.
    [Fact]
    public void ANoReplaceReportWriteOntoAFifoIsRefusedAndLeavesNoTempFile()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a FIFO is made here with libc's mkfifo");
        using TempDirectory root = new();
        string artifacts = Directory.CreateDirectory(root.Combine("artifacts")).FullName;
        string output = Path.Combine(artifacts, "report.sarif");
        SpecialFiles.Fifo(output);

        TreeWriteRefusal? refusal = TreeReportFile.Write(output, root.Path, stream => stream.WriteByte(1), overwrite: false);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.ExistsReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Equal(["report.sarif"], Names(artifacts));
    }

    // The fallback of a kernel or a file system without RENAME_NOREPLACE, run directly: link() is atomic too, so a
    // standing target is EEXIST and a free one is taken, with the source removed.
    [Fact]
    public void TheLinkFallbackTakesAFreeNameAndAnswersExistsForAStandingOne()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link fallback is Linux's");
        using TempDirectory root = new();
        string source = root.WriteFile("a.tmp", "NEW");
        string free = root.Combine("free.json");
        string taken = root.WriteFile("taken.json", "OLD");
        string second = root.WriteFile("b.tmp", "NEW");

        Assert.Equal(0, NoReplaceMove.LinkThenUnlink(source, free));
        Assert.Equal(17, NoReplaceMove.LinkThenUnlink(second, taken));

        Assert.Equal("NEW", File.ReadAllText(free));
        Assert.False(File.Exists(source));
        Assert.Equal("OLD", File.ReadAllText(taken));
        Assert.Equal("NEW", File.ReadAllText(second));
    }

    // The BCL's move of the hosts off Linux, run directly: a free name is taken, a standing file is the shared
    // "already exists" refusal.
    [Fact]
    public void TheRuntimeMoveTakesAFreeNameAndRefusesAStandingOne()
    {
        using TempDirectory root = new();
        string source = root.WriteFile("a.tmp", "NEW");
        string taken = root.WriteFile("taken.json", "OLD");
        string second = root.WriteFile("b.tmp", "NEW");

        Assert.Null(NoReplaceMove.MoveByRuntime(source, root.Combine("free.json")));
        TreeWriteRefusal? refusal = NoReplaceMove.MoveByRuntime(second, taken);

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.ExistsReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Equal("OLD", File.ReadAllText(taken));
    }

    // The link fallback's answers by errno: success, a standing target, the "no atomic no-replace move here" family —
    // refused, never a check then a rename — a link whose temp name stays, and any other failure in the kernel's words.
    [Theory]
    [InlineData(22)]
    [InlineData(38)]
    [InlineData(95)]
    [InlineData(1)]
    [InlineData(18)]
    [InlineData(31)]
    public void ALinkFallbackWithoutAHardLinkIsTheNoAtomicMoveRefusal(int errno)
    {
        TreeWriteRefusal? refusal = NoReplaceMove.AnswerLink(errno, "/repo/report.json");

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.WriteReason, refusal.Reason, StringComparison.Ordinal);
        Assert.Contains("supports neither an atomic no-replace rename nor a hard link", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOtherLinkAnswersAreSuccessExistsTheStayingTempNameAndTheKernelsOwnWords()
    {
        Assert.Null(NoReplaceMove.AnswerLink(0, "/repo/report.json"));
        Assert.StartsWith(TreeWriteMessages.ExistsReason, NoReplaceMove.AnswerLink(17, "/repo/report.json")!.Reason, StringComparison.Ordinal);
        Assert.Contains("temporary name", NoReplaceMove.AnswerLink(NoReplaceMove.TempNameStays, "/repo/report.json")!.Message, StringComparison.Ordinal);

        TreeWriteRefusal? other = NoReplaceMove.AnswerLink(13, "/repo/report.json");

        Assert.NotNull(other);
        Assert.StartsWith("the hard link onto /repo/report.json failed: ", other.Message, StringComparison.Ordinal);
    }

    // renameat2's own failures are worded as the rename's: an EPERM, EXDEV or EMLINK of the rename never claims "no hard
    // link", for link() was never tried.
    [Theory]
    [InlineData(1)]
    [InlineData(18)]
    [InlineData(31)]
    [InlineData(13)]
    public void ARenameFailureIsWordedAsTheRenamesOwn(int errno)
    {
        TreeWriteRefusal? refusal = NoReplaceMove.AnswerRename(errno, "/repo/report.json");

        Assert.NotNull(refusal);
        Assert.StartsWith(TreeWriteMessages.WriteReason, refusal.Reason, StringComparison.Ordinal);
        Assert.StartsWith("the no-replace rename onto /repo/report.json failed: ", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hard link", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRenameAnswersSuccessAndExists()
    {
        Assert.Null(NoReplaceMove.AnswerRename(0, "/repo/report.json"));
        Assert.StartsWith(TreeWriteMessages.ExistsReason, NoReplaceMove.AnswerRename(17, "/repo/report.json")!.Reason, StringComparison.Ordinal);
    }

    // The link went through but the temp name cannot be removed (its directory is read-only by then): the answer is
    // TempNameStays, never a silent success that leaves a second name of the report.
    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void ALinkWhoseTempNameCannotBeRemovedAnswersTempNameStays()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the link fallback is Linux's");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process removes a name from a read-only directory");
        using TempDirectory root = new();
        string sourceDirectory = Directory.CreateDirectory(root.Combine("src")).FullName;
        string source = Path.Combine(sourceDirectory, "a.tmp");
        File.WriteAllText(source, "NEW");
        string target = root.Combine("report.json");
        File.SetUnixFileMode(sourceDirectory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Equal(NoReplaceMove.TempNameStays, NoReplaceMove.LinkThenUnlink(source, target));
            Assert.Equal("NEW", File.ReadAllText(target));
        }
        finally
        {
            File.SetUnixFileMode(sourceDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
