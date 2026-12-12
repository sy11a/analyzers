using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The race defences of the fd-relative delete (#1246 m5), pinned through its internal seam: the seam runs after a
/// directory's name was read and classified (fstatat) and before it is opened (openat), the window a hostile tree would
/// swap the name in. A link or a file swapped in is refused by O_NOFOLLOW / O_DIRECTORY and never entered; another
/// directory swapped in is refused by the device, inode and owner recheck of the opened descriptor. Either way nothing
/// is removed through the swapped name and the refusal names the entry. Real file system, Linux only.
/// </summary>
public sealed class SafeTreeDeleteRaceTests
{
    private static uint OwnUid(TempDirectory root)
    {
        (uint Uid, uint Mode)? facts = UnixStat.TryStat(root.Path);
        _ = Assert.NotNull(facts);
        return facts.Value.Uid;
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux() && SafeTreeDelete.IsSupported, "the fd-relative delete is Linux behaviour");

    private static string Swapped(string path, string what)
        => $"{path}: {what} stands at the name now, swapped in after the name was read; it is left in place";

    // The delete `delete` runs with a seam that runs `swap` once, when it reaches `target`; asserts that it did.
    private static string? SwappingOnce(string target, Action swap, Func<Action<string>, string?> delete)
    {
        int swaps = 0;
        string? problem = delete(path =>
        {
            if (swaps is not 0 || !string.Equals(path, target, StringComparison.Ordinal))
            {
                return;
            }

            swaps++;
            swap();
        });

        Assert.Equal(1, swaps);
        return problem;
    }

    // The delete of `tree` whose classified seam runs `swap` once, when it reaches `target`; asserts that it did.
    private static string? DeleteSwapping(TempDirectory root, string tree, string target, Action swap)
        => SwappingOnce(target, swap, seam => SafeTreeDelete.Delete(tree, OwnUid(root), seam));

    [Fact]
    public void ADirectorySwappedForALinkToAnOutsideDirectory_IsNotEnteredAndIsNamed()
    {
        RequireLinux();
        using TempDirectory root = new();
        string victim = root.WriteFile("outside/dir/precious.txt", "keep");
        string outside = Path.GetDirectoryName(victim)!;
        string tree = root.Combine("tree");
        string sub = Path.GetDirectoryName(root.WriteFile("tree/sub/own.txt", "own"))!;

        string? problem = DeleteSwapping(root, tree, sub, () =>
        {
            Directory.Move(sub, root.Combine("moved"));
            TestLinks.Dir(sub, outside);
        });

        Assert.Equal(Swapped(sub, "a link or a file"), problem);
        Assert.Equal("keep", File.ReadAllText(victim));
        Assert.Equal(outside, new FileInfo(sub).LinkTarget);
        Assert.True(File.Exists(root.Combine("moved", "own.txt")));
    }

    [Fact]
    public void ADirectorySwappedForAFile_IsNotRemovedAndIsNamed()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string sub = Directory.CreateDirectory(Path.Combine(tree, "sub")).FullName;

        string? problem = DeleteSwapping(root, tree, sub, () =>
        {
            Directory.Delete(sub);
            File.WriteAllText(sub, "planted");
        });

        Assert.Equal(Swapped(sub, "a link or a file"), problem);
        Assert.Equal("planted", File.ReadAllText(sub));
    }

    [Fact]
    public void ADirectorySwappedForAnotherDirectory_IsRefusedByTheRecheckAndNotWalked()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string sub = Path.GetDirectoryName(root.WriteFile("tree/sub/own.txt", "own"))!;
        string planted = Path.Combine(sub, "planted.txt");

        // The classified directory is moved away, not removed, so the one made at its name has another inode.
        string? problem = DeleteSwapping(root, tree, sub, () =>
        {
            Directory.Move(sub, root.Combine("moved"));
            _ = Directory.CreateDirectory(sub);
            File.WriteAllText(planted, "planted");
        });

        Assert.Equal(Swapped(sub, "another directory"), problem);
        Assert.Equal("planted", File.ReadAllText(planted));
        Assert.True(File.Exists(root.Combine("moved", "own.txt")));
    }

    [Fact]
    public void ARootSwappedForALinkToAnOutsideDirectory_IsNotEnteredAndIsNamed()
    {
        RequireLinux();
        using TempDirectory root = new();
        string victim = root.WriteFile("outside/precious.txt", "keep");
        string outside = Path.GetDirectoryName(victim)!;
        string tree = Directory.CreateDirectory(root.Combine("tree")).FullName;

        string? problem = DeleteSwapping(root, tree, tree, () =>
        {
            Directory.Delete(tree);
            TestLinks.Dir(tree, outside);
        });

        Assert.Equal(Swapped(tree, "a link or a file"), problem);
        Assert.Equal("keep", File.ReadAllText(victim));
        Assert.Equal(outside, new FileInfo(tree).LinkTarget);
    }

    // The delete of `tree` whose removing seam (the window between the last check of an entry and its unlinkat) runs
    // `swap` once, when it reaches `target`; asserts that it did.
    private static string? DeleteSwappingAtRemoval(TempDirectory root, string tree, string target, Action swap)
        => SwappingOnce(target, swap, seam => SafeTreeDelete.Delete(tree, OwnUid(root), classified: null, removing: seam));

    // Fails to compile on 52bed11c (the removing seam is new, #1246); before it, a walked directory whose unlinkat met
    // ENOENT was read as gone. The directory was emptied and is moved out of the tree before its removal: it still lives
    // (getdents64 on its descriptor answers), so the delete refuses and names it, and the moved directory stays.
    [Fact]
    public void AWalkedDirectoryMovedOutOfTheTreeBeforeItsRemoval_IsRefusedNamingIt()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string sub = Path.GetDirectoryName(root.WriteFile("tree/sub/own.txt", "own"))!;
        string moved = root.Combine("moved");

        string? problem = DeleteSwappingAtRemoval(root, tree, sub, () => Directory.Move(sub, moved));

        Assert.NotNull(problem);
        Assert.Contains(sub, problem, StringComparison.Ordinal);
        Assert.Contains("moved away from its name", problem, StringComparison.Ordinal);
        Assert.True(Directory.Exists(moved));
    }

    // Fails to compile on 52bed11c (the removing seam is new, #1246). The walked, emptied directory is removed by another
    // hand right before its unlinkat: the unlinkat meets ENOENT, getdents64 on the held descriptor answers ENOENT (the
    // directory is dead), so the gone name is a success and the delete goes on - the tree goes whole.
    [Fact]
    public void AWalkedDirectoryRemovedBeforeItsRemoval_IsASuccessAndTheTreeGoesWhole()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string sub = Path.GetDirectoryName(root.WriteFile("tree/sub/own.txt", "own"))!;

        string? problem = DeleteSwappingAtRemoval(root, tree, sub, () => Directory.Delete(sub));

        Assert.Null(problem);
        Assert.False(Directory.Exists(tree));
    }

    // Fails to compile on 52bed11c (the removing seam is new, #1246). A link to an outside file is swapped in at a
    // classified file's name right before its unlinkat: the unlinkat removes the name, the link, and never follows it,
    // so the link's target survives; the tree goes whole.
    [Fact]
    public void ALinkSwappedInAtAClassifiedFileBeforeItsRemoval_IsUnlinkedAndItsTargetSurvives()
    {
        RequireLinux();
        using TempDirectory root = new();
        string victim = root.WriteFile("outside/precious.txt", "keep");
        string tree = root.Combine("tree");
        string file = root.WriteFile("tree/sub/own.txt", "own");

        string? problem = DeleteSwappingAtRemoval(root, tree, file, () =>
        {
            File.Delete(file);
            TestLinks.FileLink(file, victim);
        });

        Assert.Null(problem);
        Assert.False(Directory.Exists(tree));
        Assert.Equal("keep", File.ReadAllText(victim));
    }

    // The seam with no swap: it sees every directory of the tree, outermost first, while it still stands, and the delete
    // is the delete with no seam - the tree goes whole.
    [Fact]
    public void WithNoSwap_TheSeamSeesEveryDirectoryBeforeItIsOpened_AndTheTreeGoesWhole()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string file = root.WriteFile("tree/a/b/c.txt", "c");
        string b = Path.GetDirectoryName(file)!;
        string a = Path.GetDirectoryName(b)!;
        List<string> seen = [];

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root), path =>
        {
            Assert.True(Directory.Exists(path));
            seen.Add(path);
        });

        Assert.Null(problem);
        Assert.Equal([tree, a, b], seen);
        Assert.False(Directory.Exists(tree));
    }
}
