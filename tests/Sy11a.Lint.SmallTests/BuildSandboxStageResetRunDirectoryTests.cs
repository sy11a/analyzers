using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The run directory's reset (#1374): the stage clears it after the restore and before the first build, and BuildRetry
/// between the two attempts, through BuildSandboxStage.ResetRunDirectory. It leaves an empty directory behind; a missing
/// directory is created; a delete that fails is a BuildSandboxException naming the directory, never ignored.
/// </summary>
public sealed class BuildSandboxStageResetRunDirectoryTests : IDisposable
{
    private const UnixFileMode Writable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode ReadOnly = UnixFileMode.UserRead | UnixFileMode.UserExecute;

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-reset-rundir-").FullName;

    // A row takes write bits away; they come back before the temp root is deleted.
    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (string directory in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories).Prepend(_root))
            {
                File.SetUnixFileMode(directory, Writable);
            }
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ADirectoryWithFilesAndSubdirectories_IsLeftEmptyAndInPlace()
    {
        string runDir = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        File.WriteAllText(Path.Combine(runDir, "build-evidence.json"), "{}");
        File.WriteAllText(Path.Combine(runDir, Guid.NewGuid().ToString("D") + ".sarif"), "{}");
        string nested = Directory.CreateDirectory(Path.Combine(runDir, "nuget-http-cache", "deep")).FullName;
        File.WriteAllText(Path.Combine(nested, "entry"), "x");

        BuildSandboxStage.ResetRunDirectory(runDir);

        Assert.True(Directory.Exists(runDir), "the run directory was not created again");
        Assert.Empty(Directory.EnumerateFileSystemEntries(runDir));
    }

    [Fact]
    public void AMissingDirectory_IsCreatedEmpty()
    {
        string runDir = Path.Combine(_root, "missing");

        BuildSandboxStage.ResetRunDirectory(runDir);

        Assert.True(Directory.Exists(runDir), "the missing run directory was not created");
        Assert.Empty(Directory.EnumerateFileSystemEntries(runDir));
    }

    // A symlink inside the run directory to an outside directory holding a file: the reset removes the link, never what it
    // points at - a restore could otherwise aim the clear at any directory the run can write.
    [Fact]
    public void ALinkInsideTheDirectory_IsRemovedAndItsTargetIsLeftAlone()
    {
        string outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        string outsideFile = Path.Combine(outside, "keep.txt");
        File.WriteAllText(outsideFile, "x");
        string runDir = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(runDir, "link"), outside);

        BuildSandboxStage.ResetRunDirectory(runDir);

        Assert.True(Directory.Exists(runDir), "the run directory was not created again");
        Assert.Empty(Directory.EnumerateFileSystemEntries(runDir));
        Assert.True(Directory.Exists(outside), "the reset deleted the link's target directory");
        Assert.True(File.Exists(outsideFile), "the reset followed the link and deleted the target's file");
    }

    // The run directory itself a symlink to an outside directory holding a file: the reset removes the link and creates a
    // real, empty directory in its place; the outside directory and its file are left alone.
    [Fact]
    public void ADirectoryThatIsALink_IsReplacedByAnEmptyDirectoryAndItsTargetIsLeftAlone()
    {
        string outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        string outsideFile = Path.Combine(outside, "keep.txt");
        File.WriteAllText(outsideFile, "x");
        string runDir = Path.Combine(_root, "run");
        _ = Directory.CreateSymbolicLink(runDir, outside);

        BuildSandboxStage.ResetRunDirectory(runDir);

        Assert.True(File.Exists(outsideFile), "the reset followed the run directory's link and deleted the target's file");
        Assert.True(Directory.Exists(runDir), "the run directory was not created again");
        Assert.Null(new DirectoryInfo(runDir).LinkTarget);
        Assert.Empty(Directory.EnumerateFileSystemEntries(runDir));
    }

    // #1404: the restore (or the first build) ran repository code that swapped the run directory's parent <root>/p for a link
    // to <root>/victim, which holds a run of its own. The recursive delete would follow the parent's spelling into the victim;
    // the reset refuses first, naming where the parent resolves, and deletes nothing.
    [Fact]
    public void ARunDirectoryWhoseParentWasSwappedForALink_IsRefusedAndTheLinkTargetIsLeftAlone()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the swap is a real directory link");
        string parent = Path.Combine(_root, "p");
        string runDir = Directory.CreateDirectory(Path.Combine(parent, "run")).FullName;
        string victimRun = Directory.CreateDirectory(Path.Combine(_root, "victim", "run")).FullName;
        string victimFile = Path.Combine(victimRun, "keep.txt");
        File.WriteAllText(victimFile, "x");
        Directory.Move(parent, parent + ".moved");
        _ = Directory.CreateSymbolicLink(parent, Path.Combine(_root, "victim"));

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => BuildSandboxStage.ResetRunDirectory(runDir));

        Assert.Contains($"the run directory's parent {parent} resolves to {PathHelper.ResolveFinal(Path.Combine(_root, "victim"))}", ex.Message, StringComparison.Ordinal);
        Assert.Contains("#1404", ex.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(victimFile), "the reset followed the swapped parent and deleted the victim's file");
    }

    // A read-only subdirectory holding a file: the file cannot be unlinked, so the delete fails part-way. The reset must
    // throw, naming the run directory - the build would otherwise read whatever is left.
    [Fact]
    public void AnEntryThatCannotBeDeleted_ThrowsABuildSandboxExceptionNamingTheDirectory()
    {
        string runDir = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        string locked = Directory.CreateDirectory(Path.Combine(runDir, "locked")).FullName;
        File.WriteAllText(Path.Combine(locked, "build-evidence.json"), "{}");
        TakeTheWriteBitsAway(locked);
        Assert.SkipWhen(CanCreateFileIn(locked), "the process ignores write bits (root or CAP_DAC_OVERRIDE), so nothing is undeletable here");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => BuildSandboxStage.ResetRunDirectory(runDir));

        Assert.Contains(runDir, ex.Message, StringComparison.Ordinal);
        Assert.Contains("could not be cleared before the build", ex.Message, StringComparison.Ordinal);
        Assert.Contains("#1374", ex.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(locked, "build-evidence.json")), "the undeletable file is gone, so the row proves nothing");
    }

    // A missing run directory under a read-only parent: nothing to delete, but it cannot be created again.
    [Fact]
    public void ADirectoryThatCannotBeCreatedAgain_ThrowsABuildSandboxExceptionNamingTheDirectory()
    {
        string parent = Directory.CreateDirectory(Path.Combine(_root, "parent")).FullName;
        string runDir = Path.Combine(parent, "run");
        TakeTheWriteBitsAway(parent);
        Assert.SkipWhen(CanCreateFileIn(parent), "the process ignores write bits (root or CAP_DAC_OVERRIDE)");

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => BuildSandboxStage.ResetRunDirectory(runDir));

        Assert.Contains(runDir, ex.Message, StringComparison.Ordinal);
        Assert.Contains("could not be created again before the build", ex.Message, StringComparison.Ordinal);
    }

    private static void TakeTheWriteBitsAway(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("the row takes Unix write bits away");
        }
        else
        {
            File.SetUnixFileMode(directory, ReadOnly);
        }
    }

    private static bool CanCreateFileIn(string directory)
    {
        string probe = Path.Combine(directory, "probe");
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
