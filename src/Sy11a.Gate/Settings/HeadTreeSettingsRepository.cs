using System.Diagnostics.CodeAnalysis;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Settings;

// The view of one commit's settings: the settings file as that commit
// holds it, and the paths that commit tracks.
//
// The change is judged at its head commit, so the settings that govern
// the check are the settings of that commit (decision 0010, case 0010
// R-020). A file of the working tree that is not committed governs
// nothing: the check reads a commit and not the desk in front of it.
//
// Both gates read the settings through this one view: `sy11a-deps`
// reads the head commit through the tree listing its run already made,
// and `sy11a-git` reads the head commit and, for SYG0106, the base
// commit (#764) - each through its own one listing of that commit.
//
// Both reads hold their listing to the shared path rules of
// `TreeListingRules` before anything walks it, whoever made the
// listing: the read that lists the tree vets the listing it made, and
// the read that answers from a listing vets that listing too.
//
// The settings file of the commit is UTF-8, like the AI items the
// harnesses read and like the file the working tree holds: its bytes
// are decoded by the shared decode of the Gate layer, a UTF-8 BOM is
// dropped, and a BOM of another encoding is a refusal that names the
// encoding it found, not a guess (#844).
public sealed class HeadTreeSettingsRepository : ISettingsRepository
{
    // The byte cap of the settings file blob: the loader reads the whole
    // file and knows no ceiling of its own, so the cap only bounds a
    // hostile tree's blob the way every blob read of the head is
    // bounded - 1 MiB is far past any honest settings file, whose
    // largest member is a list of short globs.
    private const long SettingsFileCapBytes = 1_048_576;

    // The text of the settings file at the commit, or null when the
    // commit holds no such file.
    private readonly string? _settingsFileText;

    // The paths the commit tracks.
    private readonly HashSet<string> _trackedFiles;

    // The directories the tracked paths make: the prefixes of a tracked
    // path up to its last separator.
    private readonly HashSet<string> _trackedDirectories;

    private HeadTreeSettingsRepository(string? settingsFileText, IReadOnlyList<string> trackedFiles)
    {
        _settingsFileText = settingsFileText;
        _trackedFiles = new HashSet<string>(trackedFiles, StringComparer.Ordinal);
        _trackedDirectories = DirectoriesOf(trackedFiles);
    }

    // The view of one commit, read through its own tree listing: the
    // commit's tree is listed once and the settings file is read from
    // that listing. A listing git will not answer, a listing that grows
    // past the cap and a listing that holds a path past the shared path
    // rules are the problem of the settings, on the reader's own words.
    //
    // This read holds the listing it made to the rules of
    // `TreeListingRules` - the byte cap of the listing, the length of a
    // path and the depth of a path - before anything walks it, so the
    // prefix walk of the directories below never grows with the square
    // of a hostile path. The read below holds the same listing to the
    // same rules once more, so a listing that reaches it is vetted
    // twice: the second pass finds nothing the first did not, and the
    // refusal of this read keeps its own subject.
    public static async Task<HeadTreeSettingsResult> ReadAsync(
        string root,
        string commitOid,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(commitOid);

        // A commit id that is not a full object id is refused before
        // git runs: the read of the tree needs one, and a wrong-shaped
        // id would otherwise be an exception of the argument - a crash
        // of the run - where a refusal is the answer the caller reads.
        if (!LsTreeEntry.IsOid(commitOid))
        {
            return HeadTreeSettingsResult.Refused(
                $"the commit id is not a full object id: '{BoundedGit.Sanitized(commitOid)}'");
        }

        try
        {
            IReadOnlyList<GitTreeEntry> entries = await GitObjects
                .ListTreeAsync(root, commitOid, TreeListingRules.ListingCapBytes, ct)
                .ConfigureAwait(false);

            // The listing is held to the shared path rules before
            // anything walks it: a path past the length or the depth
            // cap is the problem of the settings, for the prefix walk
            // below it would grow with the square of that path.
            string? hostile = TreeListingRules.HostilePathOf(entries, "the commit's tree");
            if (hostile is { } problem)
            {
                return HeadTreeSettingsResult.Refused(problem);
            }

            return await ReadAsync(root, entries, ct).ConfigureAwait(false);
        }
        catch (GitReadException ex)
        {
            return HeadTreeSettingsResult.Refused(ex.Message);
        }
    }

    // The view of one commit, answered from the listing the caller
    // holds: the settings file is read from the listing's own entry,
    // and only when the tree carries the path - a commit without the
    // file is the defaults, and asking git for a file it does not hold
    // would only ask for a message the gate cannot read. The entry is
    // judged by the blob read itself, so a symbolic link or a gitlink
    // under the file's name is that read's refusal, never a silence
    // the loader would read as "no file". A read that fails is the
    // answer's problem: the problem message is the reader's own words,
    // and the caller names what could not be read.
    //
    // The listing this read answers from is vetted here as well as by
    // the one who holds it: this read is public, so the listing that
    // comes to it is the caller's, and the shared path rules of
    // `TreeListingRules` are applied to it here - before the blob read
    // below and before the prefix walk of the directories that follow
    // it. A caller cannot hand an unvetted listing to that walk: the
    // read above vets the listing it made itself, so a listing that
    // comes through it is vetted twice and the second pass finds
    // nothing the first did not.
    public static async Task<HeadTreeSettingsResult> ReadAsync(
        string root,
        IReadOnlyList<GitTreeEntry> entries,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(entries);

        // The listing is held to the shared path rules before anything
        // walks it: a path past the length or the depth cap is the
        // problem of the settings, whoever made the listing, for the
        // prefix walk below it would grow with the square of that path.
        string? hostile = TreeListingRules.HostilePathOf(entries, "the listing");
        if (hostile is { } problem)
        {
            return HeadTreeSettingsResult.Refused(problem);
        }

        string? settingsFileText = null;
        if (EntryOf(entries, SettingsFile.FileName) is { } entry)
        {
            try
            {
                // The bytes of the blob are read here and decoded here and
                // not by the strict decode of the blob read: the settings
                // file is UTF-8 in every gate (#844), and a BOM of another
                // encoding is a refusal that names the encoding it found -
                // the strict decode refuses it with words that name no
                // encoding, and a UTF-16 file reads like a UTF-32 one.
                // The blob read is the same read and the same refusals the
                // text read answers with, and the entry is judged before
                // git runs (GitObjects.BlobArguments), so a refusal is the
                // refusal the read would have answered.
                byte[] bytes = await BoundedGit.RunBytesAsync(
                        root,
                        GitObjects.BlobArguments(entry, SettingsFileCapBytes),
                        SettingsFileCapBytes,
                        deadline: null,
                        ct)
                    .ConfigureAwait(false);
                if (!TryDecodeSettingsFile(bytes, out settingsFileText, out string? refusal))
                {
                    return HeadTreeSettingsResult.Refused(refusal);
                }
            }
            catch (GitReadException ex)
            {
                return HeadTreeSettingsResult.Refused(ex.Message);
            }
        }

        return HeadTreeSettingsResult.Read(new HeadTreeSettingsRepository(settingsFileText, PathsOf(entries)));
    }

    // The text of the settings file of the commit, decoded from the bytes
    // of its blob, or the refusal that withheld it: the decode is the
    // shared one of the Gate layer (#844), so the BOM table and the
    // refusal words are the ones the other readers of a settings file
    // answer with. A BOM of another encoding is a refusal that names the
    // encoding it found, and the file of a commit is named by the path it
    // has in the tree - not by the disk of the machine.
    internal static bool TryDecodeSettingsFile(
        byte[] bytes,
        out string? text,
        [NotNullWhen(false)] out string? problem)
    {
        if (SettingsText.TryDecode(bytes, out text, out string? refusal))
        {
            problem = null;
            return true;
        }

        problem = SettingsFile.FileName + " " + refusal;
        return false;
    }

    // The text of the settings file at the commit, or null when the
    // commit holds none: a file that is not committed is not a file of
    // the repository the view represents.
    public string? ReadSettingsFile() => _settingsFileText;

    // True when the commit holds the path: the file itself, or a
    // directory that holds tracked files. The names are compared ordinally,
    // so the answer is the same on every system.
    public bool Exists(string repositoryPath)
    {
        ArgumentNullException.ThrowIfNull(repositoryPath);

        return _trackedFiles.Contains(repositoryPath) || _trackedDirectories.Contains(repositoryPath);
    }

    // The entry of one path in the listing, or null when the tree carries
    // no such path: the last entry of that path, for a tree cannot carry
    // one path twice.
    private static GitTreeEntry? EntryOf(IReadOnlyList<GitTreeEntry> entries, string path)
    {
        GitTreeEntry? found = null;
        foreach (GitTreeEntry entry in entries)
        {
            if (string.Equals(entry.Path, path, StringComparison.Ordinal))
            {
                found = entry;
            }
        }

        return found;
    }

    // The tracked paths of the listing: every entry's own path, whatever
    // its type - a gitlink is a path the commit tracks as much as a blob
    // is, and whether it may be read is the reader's word, not this
    // view's silence.
    private static IReadOnlyList<string> PathsOf(IReadOnlyList<GitTreeEntry> entries)
    {
        List<string> paths = [with(entries.Count)];
        foreach (GitTreeEntry entry in entries)
        {
            paths.Add(entry.Path);
        }

        return paths;
    }

    // The directories the tracked paths make: every prefix of a path up
    // to its last separator. The path "docs/rules/a.md" makes the
    // directories "docs" and "docs/rules".
    private static HashSet<string> DirectoriesOf(IReadOnlyList<string> trackedFiles)
    {
        HashSet<string> directories = [with(StringComparer.Ordinal)];
        foreach (string file in trackedFiles)
        {
            int separator = file.LastIndexOf('/', StringComparison.Ordinal);
            while (separator > 0)
            {
                directories.Add(file[..separator]);
                separator = file.LastIndexOf('/', separator - 1, StringComparison.Ordinal);
            }
        }

        return directories;
    }
}
