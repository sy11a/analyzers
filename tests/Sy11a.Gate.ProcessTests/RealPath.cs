namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The spelling of a path with every link in it resolved, component by component: what the tests expect a resolver that
/// answers in real paths to return.
/// </summary>
internal static class RealPath
{
    public static string Of(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string? parent = Path.GetDirectoryName(full);
        if (parent is null)
        {
            return full;
        }

        string current = Path.Combine(Of(parent), Path.GetFileName(full));
        FileSystemInfo? target = new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true);
        return target is null ? current : Of(target.FullName);
    }
}
