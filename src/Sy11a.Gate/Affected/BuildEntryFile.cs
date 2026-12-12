namespace Sy11a.Gate.Affected;

// A directory target resolves to its one solution, solution filter or `*.*proj`
// file among the direct children (#381); shared by sy11a-lint, sy11a-test and sy11a-arch.
public static class BuildEntryFile
{
    public static bool IsBuildEntry(string path)
    {
        string ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext))
        {
            return false;
        }

        return string.Equals(ext, ".sln", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".slnx", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".slnf", StringComparison.OrdinalIgnoreCase)
            || ext.EndsWith("proj", StringComparison.OrdinalIgnoreCase);
    }

    public static string Resolve(string targetFullPath)
    {
        if (File.Exists(targetFullPath))
        {
            if (IsBuildEntry(targetFullPath))
            {
                return targetFullPath;
            }

            throw new AffectedException(
                $"{targetFullPath} is not a solution or project file; pass a .sln / .slnx / .slnf / *.csproj etc.");
        }

        List<string> names = EntryNamesIn(targetFullPath);
        if (names.Count is not 1)
        {
            string found = names.Count is 0 ? "none" : string.Join(", ", names);
            throw new AffectedException(
                $"the directory has no / several project or solution files; name one ({targetFullPath}); found: {found}");
        }

        return Path.Combine(targetFullPath, names[0]);
    }

    private static List<string> EntryNamesIn(string directory)
    {
        List<string> names = [];
        foreach (string file in Directory.EnumerateFiles(directory))
        {
            if (IsBuildEntry(file))
            {
                names.Add(Path.GetFileName(file));
            }
        }

        names.Sort(StringComparer.Ordinal);
        return names;
    }
}
