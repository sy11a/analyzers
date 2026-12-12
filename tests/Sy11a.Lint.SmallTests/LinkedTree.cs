namespace Sy11a.Lint.SmallTests;

/// <summary>
/// A real temp directory tree for the tests of the #867 trust-path rule: directories and symbolic links the kernel resolves.
/// The root is the resolved path, so a link above the temp directory never makes a clean prefix disagree.
/// </summary>
internal sealed class LinkedTree : IDisposable
{
    public LinkedTree()
    {
        string created = Directory.CreateTempSubdirectory("sy11a-trustpath-").FullName;
        Root = ResolvedPath.Of(created);
    }

    public string Root { get; }

    public string At(string relative) => Root + "/" + relative;

    public string Dir(string relative)
    {
        string path = At(relative);
        _ = Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Makes <c>relative</c> a directory link to <paramref name="target"/>; skips the test where links cannot be made.
    /// </summary>
    public string Link(string relative, string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        string path = At(relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _ = Directory.CreateSymbolicLink(path, target);
        return path;
    }

    /// <summary>
    /// Makes <c>real/sub</c> and a link to it at each of <paramref name="links"/>: a `..` after any of them names <c>real</c>.
    /// </summary>
    public void LinksToRealSub(params string[] links)
    {
        string target = Dir("real/sub");
        foreach (string link in links)
        {
            _ = Link(link, target);
        }
    }

    public string WriteFile(string relative, string content)
    {
        string path = At(relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>
    /// Turns the directory or link at <c>relative</c> into a link to <paramref name="target"/>, as a swap between two probes would.
    /// </summary>
    public void ReplaceWithLink(string relative, string target)
    {
        string path = At(relative);
        Directory.Delete(path, recursive: Directory.ResolveLinkTarget(path, returnFinalTarget: false) is null);
        _ = Link(relative, target);
    }

    /// <summary>
    /// Turns the link at <c>relative</c> back into a plain directory.
    /// </summary>
    public void ReplaceWithDirectory(string relative)
    {
        Directory.Delete(At(relative));
        _ = Dir(relative);
    }

    /// <summary>
    /// Makes <c>relative/a</c> and <c>relative/b</c> link to each other and returns <c>relative/a</c>: nothing below it resolves.
    /// </summary>
    public string Cycle(string relative)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        string parent = Dir(relative);
        _ = Directory.CreateSymbolicLink(parent + "/a", parent + "/b");
        _ = Directory.CreateSymbolicLink(parent + "/b", parent + "/a");
        return parent + "/a";
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
