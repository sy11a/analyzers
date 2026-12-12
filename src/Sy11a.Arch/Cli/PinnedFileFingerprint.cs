using System.Globalization;
using System.Security.Cryptography;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.Cli;

// One file's fingerprint in the repository pin (#1419, RepositoryPin): the
// target of a link at the file's own name, then what the path leads to with
// links followed - the SHA-256 of a regular file's bytes, the kind of
// anything else, or the one "gone" or "unreadable" answer. Links are
// followed because every later read of the run follows them too (the
// rebuild's FileTextLoader, jscpd, git); the link's own target is in the
// fingerprint so a retargeted link is a change even where the new target
// holds the same bytes.
//
// On Linux the kind is read first (stat) and only a regular file is opened,
// so a FIFO swapped in for a pinned file is named, never opened: an open of
// a FIFO with no writer would hold the gate. The stat keeps its errno
// (#1419): only ENOENT and ENOTDIR are "gone" (UnixStat.IsGoneErrno); any
// other failure (EACCES under a directory the process cannot search) is
// "unreadable", which refuses the pin, where a bare failed stat read as
// gone and let Holding and the root manifest pin an absence that was none.
// One exception (#1419 review minor 4): for a name that is itself a link, an
// ELOOP or EACCES of the followed read (a link loop, a target under a
// directory the process cannot search; UnixStat.IsUnfollowableErrno) is the
// kind "unfollowable: errno N", which pins: the link's own target is in the
// fingerprint and the state is stable, so a retargeted link or a target that
// becomes reachable changes the fingerprint, and an ordinary repository with
// such a link is not refused. A name that is no link and cannot be stat'ed
// still refuses the pin. Off Linux (ruling Q1: the load runs unsandboxed
// there) the file is read by its path.
internal static class PinnedFileFingerprint
{
    private const string Check = "the repository pin";

    private const string Gone = "gone";

    // The start of the answer for an entry the pin could not read.
    private const string Unreadable = "unreadable";

    // The start of the followed answer of a link whose target the stat
    // cannot reach (ELOOP, EACCES), the errno follows; it pins (#1419 review
    // minor 4).
    private const string Unfollowable = "unfollowable: errno ";

    // The start of a regular file's answer, the hash follows.
    private const string HashPrefix = "sha256 ";

    // Between the link part and the followed part of a fingerprint.
    private const char Separator = '\n';

    public static string Of(string fullPath)
    {
        string link;
        try
        {
            link = new FileInfo(fullPath).LinkTarget ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unreadable + " link: " + ex.GetType().Name;
        }

        return link + Separator + Followed(fullPath, isLink: link.Length > 0);
    }

    // The fingerprint Of gives a regular file that is no link, from bytes the
    // caller read itself (PinnedManifest: one read for the hash and the
    // judged text).
    public static string OfRegularBytes(ReadOnlySpan<byte> bytes)
        => $"{Separator}{HashPrefix}{Convert.ToHexString(SHA256.HashData(bytes))}";

    // Whether a fingerprint taken at pin time pins its entry (#1419 review
    // minor 5): an entry the pin could not read (its link, its stat or its
    // bytes), or an entry with no link that is gone (a listed entry that
    // vanished after the listing), pins nothing a later change could be
    // compared with, so the pin refuses it. A link whose target is missing
    // pins the link and the missing target: a target made later changes the
    // fingerprint. A link whose target is unfollowable (the class comment)
    // pins its target text and that state the same way.
    public static bool Pins(string fingerprint)
    {
        return Split(fingerprint) is { } parts
            && !parts.Followed.StartsWith(Unreadable, StringComparison.Ordinal)
            && !IsGone(fingerprint);
    }

    // Whether the fingerprint says nothing is there: no link, and the path
    // is gone (ENOENT or ENOTDIR; a stat that failed otherwise is
    // unreadable, #1419).
    public static bool IsGone(string fingerprint)
        => Split(fingerprint) is { Link.Length: 0 } parts && string.Equals(parts.Followed, Gone, StringComparison.Ordinal);

    // Whether the path led to a regular file whose bytes were hashed.
    public static bool IsRegularFile(string fingerprint)
        => Split(fingerprint) is { } parts && parts.Followed.StartsWith(HashPrefix, StringComparison.Ordinal);

    // The link part and the followed part: the followed part is the text
    // after the last separator (it never holds one; a link target may). An
    // unreadable link has no separator and no parts.
    private static (string Link, string Followed)? Split(string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        int split = fingerprint.LastIndexOf(Separator, StringComparison.Ordinal);
        return split < 0 ? null : (fingerprint[..split], fingerprint[(split + 1)..]);
    }

    // The followed answer of a stat that failed: gone, the link's
    // unfollowable kind, or unreadable (the class comment).
    private static string FailedStat(int errno, bool isLink)
    {
        string number = errno.ToString(CultureInfo.InvariantCulture);
        if (UnixStat.IsGoneErrno(errno))
        {
            return Gone;
        }

        return isLink && UnixStat.IsUnfollowableErrno(errno) ? Unfollowable + number : Unreadable + " stat: errno " + number;
    }

    private static string Followed(string fullPath, bool isLink)
    {
        if (UnixStat.HostLimitation(Check) is null)
        {
            (uint Mode, ulong Device, ulong Inode)? read;
            int errno;
            try
            {
                read = UnixStat.TryStatIdentityKeepingErrno(fullPath, out errno);
            }
            catch (Exception ex) when (UnixStat.IsRefusableInteropFailure(ex))
            {
                return Unreadable + " stat: " + ex.GetType().Name;
            }

            if (read is not { } facts)
            {
                return FailedStat(errno, isLink);
            }

            if (!UnixStat.IsRegular(facts.Mode))
            {
                return UnixStat.KindWord(facts.Mode);
            }
        }

        try
        {
            using FileStream stream = new(fullPath, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.SequentialScan,
            });
            return HashPrefix + Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Gone;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unreadable + ": " + ex.GetType().Name;
        }
    }
}
