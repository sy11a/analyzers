using System.Runtime.Versioning;
using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The fd-relative delete of a work tree (N13 slice G): a link or a FIFO inside the tree is unlinked, never entered or
/// opened; a tree that is already gone is success, not a problem; an entry another account owns is left alone. Real
/// file system, Linux only (the delete is the kernel's unlinkat), so the rows skip elsewhere.
/// </summary>
public sealed class SafeTreeDeleteTests
{
    private const UnixFileMode OwnerReadExecute = UnixFileMode.UserRead | UnixFileMode.UserExecute;

    private const UnixFileMode OwnerAll = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static uint OwnUid(TempDirectory root)
    {
        (uint Uid, uint Mode)? facts = UnixStat.TryStat(root.Path);
        _ = Assert.NotNull(facts);
        return facts.Value.Uid;
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux() && SafeTreeDelete.IsSupported, "the fd-relative delete is Linux behaviour");

    private static void RequireModesThatBind()
    {
        RequireLinux();
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process opens and removes whatever the modes say");
    }

    // `levels` directories named "d", each inside the one before, below `tree`; returns the deepest one.
    private static string NestedChain(string tree, int levels)
    {
        string deepest = tree;
        for (int level = 0; level < levels; level++)
        {
            deepest = Path.Combine(deepest, "d");
        }

        _ = Directory.CreateDirectory(deepest);
        return deepest;
    }

    // Fails on 52bed11c (#1246, the same-device guard): the walk entered the mount, removed what the file system held and
    // then met EBUSY at its mount point. The mount point is on another device than the tree's root: it is neither
    // entered nor removed, and the refusal names it. Mounting takes the privilege, so the row runs as root only.
    [Fact]
    public void AFileSystemMountedInTheTree_IsNotEnteredAndIsRefusedNamingTheMountPoint()
    {
        RequireLinux();
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "only a privileged process can mount a file system into the tree");
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string mountPoint = Directory.CreateDirectory(Path.Combine(tree, "mnt")).FullName;
        SpecialFiles.Tmpfs(mountPoint);
        try
        {
            string kept = Path.Combine(mountPoint, "kept.txt");
            File.WriteAllText(kept, "keep");

            string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

            Assert.NotNull(problem);
            Assert.Contains("another file system is mounted", problem, StringComparison.Ordinal);
            Assert.Contains(mountPoint, problem, StringComparison.Ordinal);
            Assert.Equal("keep", File.ReadAllText(kept));
        }
        finally
        {
            SpecialFiles.Unmount(mountPoint);
        }
    }

    // A tree whose `mnt` holds `kept.txt`, deleted with a device seam that notes every entry it is called with, in order,
    // and answers `answer` for it.
    private static DeviceSeamRun DeleteWithDeviceSeam(TempDirectory root, Func<string, ulong, ulong> answer)
    {
        string tree = root.Combine("tree");
        string kept = root.WriteFile("tree/mnt/kept.txt", "keep");
        List<string> seen = [];

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root), classified: null, removing: null, device: (path, real) =>
        {
            seen.Add(path);
            return answer(path, real);
        });

        return new DeviceSeamRun(tree, Path.GetDirectoryName(kept)!, kept, problem, seen);
    }

    // Fails to compile on 52bed11c (the device seam is new, #1246); it pins the same-device guard in every gate, with no
    // privilege to mount. The seam stands the tree's `mnt` on another device than the root's: the guard refuses it with
    // the mount wording and names it, `mnt` is never entered (the seam never sees its file) and neither it nor its file
    // is removed; the refusal stops the walk, so the root stays too.
    [Fact]
    public void AnEntryTheDeviceSeamStandsOnAnotherDevice_IsNotEnteredAndIsRefusedNamingIt()
    {
        RequireLinux();
        using TempDirectory root = new();

        DeviceSeamRun run = DeleteWithDeviceSeam(root, (path, real) => path.EndsWith("/mnt", StringComparison.Ordinal) ? real + 1 : real);

        Assert.Equal(
            $"{run.MountPoint}: another file system is mounted at the name (another device than the tree's); it is left in place",
            run.Problem);
        Assert.Equal([run.Tree, run.MountPoint], run.Seen);
        Assert.Equal("keep", File.ReadAllText(run.Kept));
        Assert.True(Directory.Exists(run.Tree));
    }

    // The device seam answering the real device of every entry changes nothing: it sees every entry of the tree, and the
    // delete is the delete with no seam - the tree goes whole.
    [Fact]
    public void ADeviceSeamAnsweringTheRealDevice_ChangesNothing_AndTheTreeGoesWhole()
    {
        RequireLinux();
        using TempDirectory root = new();

        DeviceSeamRun run = DeleteWithDeviceSeam(root, (_, real) => real);

        Assert.Null(run.Problem);
        Assert.Equal([run.Tree, run.MountPoint, run.Kept], run.Seen);
        Assert.False(Directory.Exists(run.Tree));
    }

    [Fact]
    public void ALinkToAFileInsideTheTree_IsUnlinkedAndItsTargetSurvives()
    {
        RequireLinux();
        using TempDirectory root = new();
        string target = root.WriteFile("outside/precious.txt", "keep");
        string tree = root.Combine("tree");
        _ = Directory.CreateDirectory(Path.Combine(tree, "sub"));
        TestLinks.FileLink(Path.Combine(tree, "sub", "link"), target);

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

        Assert.Null(problem);
        Assert.False(Directory.Exists(tree));
        Assert.Equal("keep", File.ReadAllText(target));
    }

    [Fact]
    public void ALinkToADirectoryInsideTheTree_IsUnlinkedAndNothingBehindItIsDeleted()
    {
        RequireLinux();
        using TempDirectory root = new();
        string victim = root.WriteFile("outside/dir/precious.txt", "keep");
        string tree = root.Combine("tree");
        _ = Directory.CreateDirectory(tree);
        TestLinks.Dir(Path.Combine(tree, "dirlink"), Path.GetDirectoryName(victim)!);

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

        Assert.Null(problem);
        Assert.False(Directory.Exists(tree));
        Assert.Equal("keep", File.ReadAllText(victim));
    }

    [Fact]
    public void ALinkAsTheRootOfTheDelete_IsUnlinkedAndItsTargetSurvives()
    {
        RequireLinux();
        using TempDirectory root = new();
        string victim = root.WriteFile("outside/dir/precious.txt", "keep");
        string link = root.Combine("rootlink");
        TestLinks.Dir(link, Path.GetDirectoryName(victim)!);

        string? problem = SafeTreeDelete.Delete(link, OwnUid(root));

        Assert.Null(problem);
        Assert.Null(new FileInfo(link).LinkTarget);
        Assert.False(Path.Exists(link));
        Assert.Equal("keep", File.ReadAllText(victim));
    }

    [Fact]
    public void AFifoInsideTheTree_IsUnlinkedWithoutBeingOpened()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        _ = Directory.CreateDirectory(tree);
        SpecialFiles.Fifo(Path.Combine(tree, "pipe"));

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

        Assert.Null(problem);
        Assert.False(Directory.Exists(tree));
    }

    [Fact]
    public void ANestedTreeOfFilesAndDirectories_IsRemovedWhole()
    {
        RequireLinux();
        using TempDirectory root = new();
        _ = root.WriteFile("tree/a/b/c.txt", "c");
        _ = root.WriteFile("tree/a/d.txt", "d");
        _ = root.WriteFile("tree/e.txt", "e");

        string? problem = SafeTreeDelete.Delete(root.Combine("tree"), OwnUid(root));

        Assert.Null(problem);
        Assert.False(Directory.Exists(root.Combine("tree")));
        Assert.True(Directory.Exists(root.Path));
    }

    [Fact]
    public void ATreeThatIsAlreadyGone_IsSuccessWithNoProblemLine()
    {
        RequireLinux();
        using TempDirectory root = new();

        Assert.Null(SafeTreeDelete.Delete(root.Combine("never-there"), OwnUid(root)));
        Assert.Null(SafeTreeDelete.Delete(root.Combine("no-parent", "never-there"), OwnUid(root)));
    }

    [Fact]
    public void AnEntryAnotherAccountOwns_IsLeftAlone()
    {
        RequireLinux();
        using TempDirectory root = new();
        string file = root.WriteFile("tree/keep.txt", "keep");

        string? problem = SafeTreeDelete.Delete(root.Combine("tree"), OwnUid(root) + 1);

        Assert.Null(problem);
        Assert.True(File.Exists(file));
    }

    // The root of the file system names no entry of a parent directory: the walk refuses it instead of guessing.
    [Fact]
    public void TheRootOfTheFileSystem_NamesNoEntryAndIsRefused()
    {
        RequireLinux();
        using TempDirectory root = new();

        string? problem = SafeTreeDelete.Delete("/", OwnUid(root));

        Assert.NotNull(problem);
        Assert.StartsWith("the tree / names no entry of a directory", problem, StringComparison.Ordinal);
    }

    // The depth cap (MaxDepth 256): the tree's root is depth 0, so a chain of 255 directories below it is removed whole.
    [Fact]
    public void ATreeNestedToTheCap_IsRemovedWhole()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        _ = NestedChain(tree, 255);

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

        Assert.Null(problem);
        Assert.False(Directory.Exists(tree));
    }

    // One level deeper than the cap: the walk does not descend into the directory at depth 256, which stays where it is and
    // is named by the refusal.
    [Fact]
    public void ATreeNestedDeeperThanTheCap_IsRefusedAtTheCapAndItsDeepestDirectoryStays()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string deepest = NestedChain(tree, 256);

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

        Assert.Equal($"{deepest}: the tree is nested deeper than 256 directories, left in place", problem);
        Assert.True(Directory.Exists(deepest));
    }

    // A file the kernel will not unlink (its directory is read-only): the refusal is the errno's own wording, it names the
    // file, and the walk stops there with the file and its directory in place.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AFileInAReadOnlyDirectory_IsRefusedNamingTheFile()
    {
        RequireModesThatBind();
        using TempDirectory root = new();
        string file = root.WriteFile("tree/locked/keep.txt", "keep");
        string locked = Path.GetDirectoryName(file)!;
        File.SetUnixFileMode(locked, OwnerReadExecute);
        try
        {
            string? problem = SafeTreeDelete.Delete(root.Combine("tree"), OwnUid(root));

            Assert.NotNull(problem);
            Assert.StartsWith($"could not remove {file}: ", problem, StringComparison.Ordinal);
            Assert.Equal("keep", File.ReadAllText(file));
        }
        finally
        {
            File.SetUnixFileMode(locked, OwnerAll);
        }
    }

    // A directory the walk cannot open (no permission at all): the open's errno is the refusal, naming the directory,
    // and the directory stays.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ADirectoryThatCannotBeOpened_IsRefusedNamingIt()
    {
        RequireModesThatBind();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string sealedDirectory = Directory.CreateDirectory(Path.Combine(tree, "sealed")).FullName;
        File.SetUnixFileMode(sealedDirectory, UnixFileMode.None);
        try
        {
            string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

            Assert.NotNull(problem);
            Assert.StartsWith($"could not remove {sealedDirectory}: ", problem, StringComparison.Ordinal);
            Assert.True(Directory.Exists(sealedDirectory));
        }
        finally
        {
            File.SetUnixFileMode(sealedDirectory, OwnerAll);
        }
    }

    // A name whose bytes are not UTF-8 is removed like any other (#1246 m6): the walk hands the kernel the raw bytes the
    // directory holds, so the name and the directories above it go, and nothing is reported.
    [Fact]
    public void ANameThatIsNotUtf8_IsRemovedWithTheDirectoriesAboveIt()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string holder = Directory.CreateDirectory(Path.Combine(tree, "sub")).FullName;
        byte[] rawName = [.. Encoding.UTF8.GetBytes(holder + "/bad"), 0xFF];
        SpecialFiles.RawDirectory(rawName);
        try
        {
            string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

            Assert.Null(problem);
            Assert.False(Directory.Exists(tree));
        }
        finally
        {
            if (Directory.Exists(holder))
            {
                SpecialFiles.RemoveRawDirectory(rawName);
            }
        }
    }

    // One delete through the device seam: the tree, its `mnt`, the file in it, the refusal and the entries the seam saw.
    private sealed record DeviceSeamRun(string Tree, string MountPoint, string Kept, string? Problem, IReadOnlyList<string> Seen);
}
