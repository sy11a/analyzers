namespace Sy11a.Gate.FileTree;

// The boundary of a walk: the decisions that hold a path against the root of
// the repository, and the comparison of two paths they rest on.
public static class PathBoundary
{
    // True when the two paths are the same place: the same path after the
    // normalisation (the trailing separator does not count, the prefix of the
    // device namespace does not count).
    //
    // The comparison is the one of the file system: the case counts only
    // where the file system ignores it.
    public static bool SamePath(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        return string.Equals(Normalized(a), Normalized(b), Comparison);
    }

    // True when the path lies under the directory: a whole segment below it,
    // and not the directory itself and not a name that begins with the same
    // letters.
    public static bool IsUnderPath(string path, string directory)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(directory);

        string prefix = Normalized(directory);
        if (!prefix.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) && !prefix.EndsWith(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            prefix += Path.DirectorySeparatorChar;
        }

        return Normalized(path).StartsWith(prefix, Comparison);
    }

    public static bool IsAtOrUnder(string path, string root)
        => SamePath(path, root) || IsUnderPath(path, root);

    // The comparison of two paths. The case counts only where the file system
    // ignores it (Windows and macOS), so that the decision of the walk is at
    // least as loose as the file system: two names that the file system holds
    // for one name are one name for the walk too. On a file system that tells
    // the case apart, two names that differ are two names.
    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    // The path as it is compared: the full path, without the trailing
    // separator and without the prefix of the device namespace.
    //
    // The prefix of the device namespace ('\\?\C:\repo', '\\.\C:\repo') names
    // the same place as the plain path ('C:\repo'), and the UNC form
    // ('\\?\UNC\server\share') names the same place as '\\server\share'. A
    // comparison that kept the prefixes would hold one place for two names.
    private static string Normalized(string path)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            full = WithoutDevicePrefix(full);
        }

        return Path.TrimEndingDirectorySeparator(full);
    }

    // The path without the prefix of the device namespace: '\\?\C:\repo' is
    // 'C:\repo', '\\.\C:\repo' is 'C:\repo' and '\\?\UNC\server\share' is
    // '\\server\share'.
    private static string WithoutDevicePrefix(string path)
    {
        string rest;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            rest = path[4..];
        }
        else if (path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            rest = path[4..];
        }
        else
        {
            return path;
        }

        return rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)
            ? @"\\" + rest[4..]
            : rest;
    }
}
