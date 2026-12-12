using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Settings;

namespace Sy11a.Opsec.Inputs;

// The settings view of the git index (case 0013 R-030): the loader of
// sy11a-analyzers.json reads the tracked file - the index blob the scan
// itself would read - never a file of the working tree, so an untracked or
// ignored file cannot change what the gate reads. Both modes read through
// this one view: the index holds the same settings file whether the run
// scans every entry or the staged paths only.
//
// The interface of the view is synchronous, so the text of the settings
// file is read once, when the view is built (through the run's one batched
// reader), and the refusals are raised by ReadSettingsFile, where the
// loader turns them into one error of the file - the same shape as the docs
// gate's IndexSettingsRepository and the shared HeadTreeSettingsRepository.
internal sealed class IndexSettingsView : ISettingsRepository
{
    private readonly string? _settingsText;

    private readonly string? _refusal;

    private readonly HashSet<string> _trackedFiles;

    private readonly HashSet<string> _trackedDirectories;

    private IndexSettingsView(string? settingsText, string? refusal, IReadOnlyList<string> trackedFiles)
    {
        _settingsText = settingsText;
        _refusal = refusal;
        _trackedFiles = new HashSet<string>(trackedFiles, StringComparer.Ordinal);
        _trackedDirectories = DirectoriesOf(trackedFiles);
    }

    // The view of the index listing the run already made (ScanLoad's own
    // `git ls-files -s`): the settings entry is picked from the listing,
    // and its blob is read through the run's batched reader - the same read
    // the scan makes, the same caps - and only when the index carries the
    // path. A listing that refuses, a blob the store will not serve and a
    // file that is no regular tracked file are the settings' own problem
    // (SY-SETTINGS, exit 2), on the reader's own words.
    public static async Task<IndexSettingsResult> CreateAsync(
        string repositoryRoot,
        IReadOnlyList<IndexEntry> index,
        BlobReader reader,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(reader);

        IndexEntry? entry = SettingsEntryOf(index);
        if (entry is null)
        {
            // No file means the defaults (R-030): a repository never has to ship one.
            return IndexSettingsResult.Read(new IndexSettingsView(settingsText: null, refusal: null, PathsOf(index)));
        }

        if (entry.IsSymbolicLink)
        {
            // The refusal of the disk adapter, on the mode of the index: a link can
            // name a file outside the repository, and the gate reads the repository
            // and nothing else.
            return IndexSettingsResult.Refused(
                "The settings file '" + SettingsFile.FileName + "' is a symbolic link; the gate reads only a regular file of the repository.");
        }

        if (entry.IsGitlink)
        {
            return IndexSettingsResult.Refused(
                "The settings file '" + SettingsFile.FileName + "' is not a regular file of the repository.");
        }

        try
        {
            IReadOnlyDictionary<string, long> sizes = await BlobSizes.ReadAsync(repositoryRoot, [entry.Oid], ct).ConfigureAwait(false);
            if (!sizes.TryGetValue(entry.Oid, out long size))
            {
                return IndexSettingsResult.Refused(
                    "git ls-files -s names the object " + entry.Oid + ", which the object store holds as no blob");
            }

            GitTreeEntry blob = new(entry.Mode, GitTreeEntryType.Blob, entry.Oid, size, entry.Path);
            byte[] bytes = await reader.Batch.ReadBlobBytesAsync(blob, ct).ConfigureAwait(false);
            if (!SettingsText.TryDecode(bytes, out string? text, out string? refusal))
            {
                return IndexSettingsResult.Refused(
                    "The settings file '" + SettingsFile.FileName + "' " + refusal);
            }

            return IndexSettingsResult.Read(new IndexSettingsView(text, refusal: null, PathsOf(index)));
        }
        catch (GitReadException ex)
        {
            return IndexSettingsResult.Refused(ex.Message);
        }
    }

    // The text of the settings file at the root of the repository, or null
    // when the index holds none. A path that is not a regular file of the
    // index is refused, as the disk adapter refuses it.
    public string? ReadSettingsFile()
    {
        if (_refusal is null)
        {
            return _settingsText;
        }

        throw new InvalidDataException(_refusal);
    }

    // True when the index holds the path: a tracked file, or a tracked
    // directory. The comparison is ordinal, so the answer is the same on
    // every system.
    public bool Exists(string repositoryPath)
    {
        ArgumentNullException.ThrowIfNull(repositoryPath);
        return _trackedFiles.Contains(repositoryPath) || _trackedDirectories.Contains(repositoryPath);
    }

    // The settings entry of the listing: the same deterministic choice the
    // scan makes (ScanLoad) - the resolved stage 0, else the highest
    // unmerged stage - so the run reads one blob, never two versions of the
    // file.
    private static IndexEntry? SettingsEntryOf(IReadOnlyList<IndexEntry> index)
    {
        IndexEntry? chosen = null;
        foreach (IndexEntry entry in index)
        {
            if (!string.Equals(entry.Path, SettingsFile.FileName, StringComparison.Ordinal))
            {
                continue;
            }

            if (chosen is null || entry.Stage is 0 || (chosen.Stage is not 0 && entry.Stage > chosen.Stage))
            {
                chosen = entry;
            }
        }

        return chosen;
    }

    // The tracked paths of the listing: every entry's own path, whatever its
    // type - a gitlink is a path the index tracks as much as a blob is.
    private static IReadOnlyList<string> PathsOf(IReadOnlyList<IndexEntry> index)
    {
        List<string> paths = [with(index.Count)];
        foreach (IndexEntry entry in index)
        {
            paths.Add(entry.Path);
        }

        return paths;
    }

    // The directories the tracked paths make: every prefix of a path up to
    // its last separator. The path "docs/rules/a.md" makes the directories
    // "docs" and "docs/rules".
    private static HashSet<string> DirectoriesOf(IReadOnlyList<string> trackedFiles)
    {
        HashSet<string> directories = [with(StringComparer.Ordinal)];
        foreach (string file in trackedFiles)
        {
            string[] segments = file.Split('/');
            for (int end = 1; end < segments.Length; end++)
            {
                directories.Add(string.Join('/', segments, 0, end));
            }
        }

        return directories;
    }
}
