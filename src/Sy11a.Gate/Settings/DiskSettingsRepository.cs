namespace Sy11a.Gate.Settings;

// The disk adapter of the repository view: it reads the working tree of a
// repository root. A gate that must read only tracked files (case 0009
// R-005) has the git index and hands the loader a view of its own; this
// adapter is for the callers that have no index, and it sees everything the
// working tree holds, tracked or not.
//
// The view refuses symbolic links: a link can read or confirm a file outside
// the repository, and the gate reads the repository and nothing else.
public sealed class DiskSettingsRepository : ISettingsRepository
{
    private readonly string _repositoryRoot;

    public DiskSettingsRepository(string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        _repositoryRoot = repositoryRoot;
    }

    // The text of the settings file at the root of the working tree, or
    // null when the tree holds none. A directory under the name of the
    // file is refused: the repository owns the file and writes it, and a
    // directory there is not a file the gate could read. A symbolic link is
    // refused as well: it points somewhere else, and the gate reads only
    // the files of the repository itself. The file is UTF-8, like the AI
    // items the harnesses read: the bytes are decoded as UTF-8, a UTF-8
    // BOM is dropped, and a BOM of another encoding is a settings error
    // naming the encoding, not a guess (#844).
    //
    // The file is found with the same exact-case lookup the path check
    // uses, so the file system of a case-insensitive system cannot hand the
    // gate a file under another name than the one the repository declared.
    public string? ReadSettingsFile()
    {
        string? entry = FindEntry(_repositoryRoot, SettingsFile.FileName);
        if (entry is null)
        {
            return null;
        }

        if (IsLink(entry))
        {
            throw new InvalidDataException(
                "The settings file '" + SettingsFile.FileName + "' is a symbolic link; the gate reads only a regular file of the repository.");
        }

        if (Directory.Exists(entry))
        {
            throw new InvalidDataException(
                "The settings file '" + SettingsFile.FileName + "' is a directory, not a file.");
        }

        if (!SettingsText.TryDecode(File.ReadAllBytes(entry), out string? text, out string? refusal))
        {
            throw new InvalidDataException(
                "The settings file '" + SettingsFile.FileName + "' " + refusal);
        }

        return text;
    }

    // The path in the working tree, resolved segment by segment with an
    // ordinal comparison: the answer is the same on every system, while
    // the file system of Windows would fold the case of a name. A segment
    // that is a symbolic link is not part of the tree the gate reads: the
    // link could name a file outside the repository, so the path does not
    // exist for the gate.
    public bool Exists(string repositoryPath)
    {
        ArgumentNullException.ThrowIfNull(repositoryPath);

        string current = _repositoryRoot;
        foreach (string segment in repositoryPath.Split('/'))
        {
            string? next = FindEntry(current, segment);
            if (next is null)
            {
                return false;
            }

            if (IsLink(next))
            {
                return false;
            }

            current = next;
        }

        return File.Exists(current) || Directory.Exists(current);
    }

    // The entry of a directory whose name is the segment, or null when the
    // directory has no such entry. The names are compared ordinally, so a
    // name that differs only in case is another name.
    private static string? FindEntry(string directory, string segment)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            if (string.Equals(Path.GetFileName(entry), segment, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    // True when the entry is a symbolic link. The link itself is asked
    // about, not its target: a link that names a file outside the
    // repository is exactly what the view refuses.
    private static bool IsLink(string path)
    {
        FileInfo info = new(path);
        return info.LinkTarget is not null;
    }
}
