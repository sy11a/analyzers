using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Docs.Repository;

// The settings view of a repository that has a git index (case 0009 R-005,
// decision 0010): the loader of `sy11a-analyzers.json` reads the tracked
// file, never a file of the working tree, so an untracked or ignored file
// cannot change what the gate reads.
//
// The interface of the view is synchronous, so the text of the settings
// file is read once, when the view is built, and the refusals are raised
// by ReadSettingsFile, where the loader turns them into one error of the
// file (the same way the disk adapter does).
internal sealed class IndexSettingsRepository : ISettingsRepository
{
    private readonly RepositorySnapshot _snapshot;
    private readonly string? _settingsText;
    private readonly string? _refusal;

    private IndexSettingsRepository(RepositorySnapshot snapshot, string? settingsText, string? refusal)
    {
        _snapshot = snapshot;
        _settingsText = settingsText;
        _refusal = refusal;
    }

    // The view of the settings file of a snapshot. The file is read here,
    // once: the interface of the view has no way to await.
    public static async Task<IndexSettingsRepository> CreateAsync(RepositorySnapshot snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!snapshot.TryGetEntry(SettingsFile.FileName, out IndexEntry? entry))
        {
            return new IndexSettingsRepository(snapshot, settingsText: null, refusal: null);
        }

        if (entry.IsSymlink)
        {
            // A link can name a file outside the repository, and the gate
            // reads the repository and nothing else: the refusal of the
            // disk adapter, on the mode of the index.
            return new IndexSettingsRepository(snapshot, settingsText: null, refusal: LinkRefusal());
        }

        if (!entry.IsRegular)
        {
            return new IndexSettingsRepository(snapshot, settingsText: null, refusal: NotAFileRefusal());
        }

        // A file of the index that cannot be read is a refusal, not a
        // failure of the run: the gate must not read another file instead,
        // and the loader turns the refusal into the error of the settings.
        // The bytes are decoded through the decode the Gate layer keeps
        // (#844), so a settings file of another encoding is the same
        // settings error here as on the disk of the repository.
        string? text;
        try
        {
            if (!SettingsText.TryDecode((await snapshot.ReadBytesAsync(entry, ct).ConfigureAwait(false)).Span, out text, out string? refusal))
            {
                return new IndexSettingsRepository(snapshot, settingsText: null, refusal: NotUtf8Refusal(refusal));
            }
        }
        catch (IOException ex)
        {
            return new IndexSettingsRepository(snapshot, settingsText: null, refusal: UnreadableRefusal(ex));
        }
        catch (UnauthorizedAccessException ex)
        {
            return new IndexSettingsRepository(snapshot, settingsText: null, refusal: UnreadableRefusal(ex));
        }

        return new IndexSettingsRepository(snapshot, text, refusal: null);
    }

    // The text of the settings file at the root of the repository, or null
    // when the index holds none. A path that is not a regular file of the
    // repository is refused, as the disk adapter refuses it.
    public string? ReadSettingsFile()
    {
        if (_refusal is not null)
        {
            throw new InvalidDataException(_refusal);
        }

        return _settingsText;
    }

    // True when the index holds the path: a tracked file, or a tracked
    // directory. The comparison is ordinal, so the answer is the same on
    // every system.
    public bool Exists(string repositoryPath)
    {
        ArgumentNullException.ThrowIfNull(repositoryPath);
        return _snapshot.IsTracked(repositoryPath) || _snapshot.IsTrackedDirectory(repositoryPath);
    }

    private static string LinkRefusal()
        => "The settings file '" + SettingsFile.FileName + "' is a symbolic link; the gate reads only a regular file of the repository.";

    private static string UnreadableRefusal(Exception ex)
        => "The settings file '" + SettingsFile.FileName + "' cannot be read: " + ex.Message;

    // The refusal of the decode (#844), worded like the disk adapter words
    // it, so the operator hears what the file is and what to do about it.
    private static string NotUtf8Refusal(string? refusal)
        => "The settings file '" + SettingsFile.FileName + "' " + refusal;

    private static string NotAFileRefusal()
        => "The settings file '" + SettingsFile.FileName + "' is not a regular file of the repository.";
}
