using System.Runtime.Versioning;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1447: a host directory the gate may bind as a profile workspace outside <c>$HOME</c> - one reached without links whose
/// parents, from <c>/</c> down, only root may write - and a host link above every writable folder. A test cannot make such a
/// directory without root, so the rows take the host's own (<c>/usr/share</c>, <c>/lib</c>) and skip where the host differs.
/// The parents are judged here on their owner and mode bits alone, not by the walk under test (WritableParentWalk). Linked
/// into Sy11a.Lint.SmallTests.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class RootOnlyDirectory
{
    private const UnixFileMode OthersOrGroupWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    // A real directory outside every fixture whose parents are another account's (root's; the test sandbox shows root as nobody)
    // and closed to the group and others; the row skips when
    // the host has none, or when the test runs as root (root may write every folder).
    public static string Find()
    {
        const string directory = "/usr/share";
        Assert.SkipWhen(RootUserAdvisory.EffectiveUserId() is 0, "the test runs as root, which may write every folder");
        Assert.SkipUnless(
            Directory.Exists(directory) && string.Equals(PathHelper.ResolveFinal(directory), directory, StringComparison.Ordinal),
            $"{directory} is missing or reached through a link on this host");
        Assert.SkipUnless(
            ParentsOf(directory).All(parent => ClosedToMe(parent)),
            $"a folder above {directory} is the test account's own or open to its group or others on this host");
        return directory;
    }

    // A link directly under "/" to a real directory (the merged /usr layout's /lib), and a directory below it; the row skips when
    // the host has no such link or runs the test as root.
    public static (string Link, string Below) LinkUnderRoot()
    {
        Assert.SkipWhen(RootUserAdvisory.EffectiveUserId() is 0, "the test runs as root, which may write every folder");
        Assert.SkipUnless(ClosedToMe("/"), "the test account may write / on this host");
        string[] candidates = ["/lib", "/bin", "/sbin", "/lib64"];
        string link = candidates.FirstOrDefault(candidate => new FileInfo(candidate).LinkTarget is not null && Directory.Exists(candidate)) ?? string.Empty;
        Assert.SkipWhen(link.Length is 0, "this host has no link to a directory directly under /");
        return (link, Path.Combine(link, "sy11a-below"));
    }

    // Not the test account's own and closed to the group and others: the account cannot write it (ACLs aside).
    private static bool ClosedToMe(string folder)
    {
        return UnixStat.TryLStatOwnerAndMode(folder) is { } facts
            && facts.Uid != RootUserAdvisory.EffectiveUserId()
            && (File.GetUnixFileMode(folder) & OthersOrGroupWrite) is UnixFileMode.None;
    }

    private static IEnumerable<string> ParentsOf(string path)
    {
        for (string? parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
        {
            yield return parent;
        }
    }
}
