using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The names of a tree the fd-relative delete removes are the tree's own (#1246): a name whose bytes are not UTF-8 is
/// removed like any other (m6: it reaches the kernel as the raw bytes it is), and a refusal names an entry in its shown
/// form only (m2: an escape, a newline or a byte that is not UTF-8 is written escaped, a long name is cut, and so is a
/// long path). Real file system, Linux only; the names that are not UTF-8 are made through libc on raw bytes (RawNames),
/// which the BCL cannot.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class SafeTreeDeleteHostileNameTests
{
    // EACCES: the unlink of a name in a directory without write permission.
    private const int PermissionDenied = 13;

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
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process removes whatever the modes say");
    }

    // The refusal of the delete of `tree` whose directory `locked` is read-only: the walk stops at the first entry of it.
    private static string? DeleteWithLockedDirectory(TempDirectory root, string tree, string locked)
    {
        File.SetUnixFileMode(locked, OwnerReadExecute);
        try
        {
            return SafeTreeDelete.Delete(tree, OwnUid(root));
        }
        finally
        {
            File.SetUnixFileMode(locked, OwnerAll);
        }
    }

    private static string Denied => Marshal.GetPInvokeErrorMessage(PermissionDenied);

    [Fact]
    public void ATreeOfNamesThatAreNotUtf8_IsRemovedWhole()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = Directory.CreateDirectory(root.Combine("tree")).FullName;
        string plain = Directory.CreateDirectory(Path.Combine(tree, "plain")).FullName;
        byte[] badDirectory = RawNames.Under(tree, (byte)'d', 0xFF);
        byte[] nested = [.. badDirectory, (byte)'/', 0xC3];
        RawNames.MakeDirectory(badDirectory);
        RawNames.MakeDirectory(nested);
        RawNames.MakeFile([.. badDirectory, (byte)'/', (byte)'f', 0xFE, 0xFD]);
        RawNames.MakeFile([.. nested, (byte)'/', 0x80]);
        RawNames.MakeFile(RawNames.Under(plain, (byte)'x', 0xC0, 0xAF));
        RawNames.MakeFile(RawNames.Under(tree, 0xE2, 0x82));

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

        Assert.Null(problem);
        Assert.False(Directory.Exists(tree));
        Assert.False(RawNames.Exists(badDirectory));
    }

    [Fact]
    public void AnEscapeAndANewlineInAName_AreShownEscapedInTheRefusal()
    {
        RequireModesThatBind();
        using TempDirectory root = new();
        string file = root.WriteFile("tree/locked/a\u001B[31m\nb", "keep");
        string locked = Path.GetDirectoryName(file)!;

        string? problem = DeleteWithLockedDirectory(root, root.Combine("tree"), locked);

        Assert.Equal($"could not remove {locked}/a\\u001B[31m\\u000Ab: {Denied}", problem);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void ANameThatIsNotUtf8_IsShownByteByByteInTheRefusal()
    {
        RequireModesThatBind();
        using TempDirectory root = new();
        string locked = Directory.CreateDirectory(root.Combine("tree", "locked")).FullName;
        byte[] raw = RawNames.Under(locked, (byte)'b', (byte)'a', (byte)'d', 0xFF);
        RawNames.MakeFile(raw);
        try
        {
            string? problem = DeleteWithLockedDirectory(root, root.Combine("tree"), locked);

            Assert.Equal($"could not remove {locked}/bad\\xFF: {Denied}", problem);
            Assert.True(RawNames.Exists(raw));
        }
        finally
        {
            RawNames.TryRemove(raw);
        }
    }

    [Fact]
    public void ANameOfTheLongestLength_IsShownCutAtTheNameCap()
    {
        RequireModesThatBind();
        using TempDirectory root = new();
        string file = root.WriteFile("tree/locked/" + new string('x', 255), "keep");
        string locked = Path.GetDirectoryName(file)!;

        string? problem = DeleteWithLockedDirectory(root, root.Combine("tree"), locked);

        Assert.Equal($"could not remove {locked}/{new string('x', UntrustedText.NameCap)} [cut: 255 bytes]: {Denied}", problem);
        Assert.True(File.Exists(file));
    }

    // Every name of the chain is short and shown whole (21 escapes, 126 characters), but the chain is deep enough that the
    // shown path would pass the text cap: the refusal names the path up to the last whole name that fits, and the cut
    // marker after it, so a deep tree cannot make a problem line of unbounded length.
    [Fact]
    public void ADeepPathOfEscapedNames_IsShownCutAtTheTextCapInTheRefusal()
    {
        RequireModesThatBind();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string name = new('\u001B', 21);
        string locked = tree;
        for (int level = 0; level < 40; level++)
        {
            locked = Path.Combine(locked, name);
        }

        string file = Path.Combine(Directory.CreateDirectory(locked).FullName, "kept");
        File.WriteAllText(file, "keep");

        string? problem = DeleteWithLockedDirectory(root, tree, locked);

        string shownLevel = "/" + string.Concat(Enumerable.Repeat("\\u001B", 21));
        int whole = (UntrustedText.TextCap - tree.Length) / shownLevel.Length;
        string shown = tree + string.Concat(Enumerable.Repeat(shownLevel, whole)) + UntrustedText.CutMarker;
        Assert.True(whole < 40);
        Assert.Equal($"could not remove {shown}: {Denied}", problem);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void ADirectoryNamedWithAnEscape_IsShownEscapedInTheDepthRefusal()
    {
        RequireLinux();
        using TempDirectory root = new();
        string tree = root.Combine("tree");
        string top = Path.Combine(tree, "e\u001B]0;title\u0007");
        string deepest = top;
        for (int level = 1; level < 256; level++)
        {
            deepest = Path.Combine(deepest, "d");
        }

        _ = Directory.CreateDirectory(deepest);

        string? problem = SafeTreeDelete.Delete(tree, OwnUid(root));

        string shownTop = Path.Combine(tree, "e\\u001B]0;title\\u0007");
        Assert.Equal($"{shownTop}{deepest[top.Length..]}: the tree is nested deeper than 256 directories, left in place", problem);
        Assert.True(Directory.Exists(deepest));
    }
}
