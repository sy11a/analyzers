using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Sy11a.Gate;

namespace Sy11a.Deps.Mirror;

// The on-disk half of the mirror (case 0011 R-020): one directory under the
// user's cache, and for every source one data file with one sidecar beside
// it. Writes never touch the published files: a download fills a temp file
// in the same directory and `Commit` renames the pair into place, so a
// reader either sees the previous copy whole or the new one whole, and a
// failed download fails closed: either the previous pair exactly as it
// was, or — when the commit's second rename failed — a pair that reads
// unreadable until the next update.
internal sealed class MirrorStore(string directory)
{
    // The directory every source lives in, trimmed of any trailing
    // separator once here: `DirectoryInfo` of a path that ends in one
    // follows a link instead of naming it, so the store's link check
    // would never see the link (review 1.2-r2, item N4). It shadows
    // System.IO.Directory inside this class, so the static calls there
    // carry their namespace.
    public string Directory { get; } = Path.TrimEndingDirectorySeparator(directory);

    // Where `mirror update` writes: `~/.cache/sy11a-deps` (V14), the user's
    // cache and not the repository — the mirror is the operator's data, not
    // a checkout's.
    public static string DefaultDirectory() => Path.Combine(ToolDownload.CacheRoot(), "sy11a-deps");

    // The data file of a source.
    public string DataPath(MirrorSource source) => Path.Combine(Directory, source.FileName);

    // The sidecar beside it: the data file's own name plus `.meta.json`, so
    // a directory listing names the pair together.
    public string SidecarPath(MirrorSource source) => DataPath(source) + ".meta.json";

    // A fresh temp file for one download. CreateNew reserves the name — a
    // file that already sits in the directory fails the call instead of
    // being reused, and the random name makes a planted one useless. The
    // file is created empty; the caller fills it and hands it to Commit or
    // Discard. The temp files of runs that were killed before they could
    // discard are swept here first.
    public string CreateTempFile()
    {
        EnsureDirectory();
        SweepStaleTempFiles();
        string path = Path.Combine(Directory, ".tmp-" + Path.GetRandomFileName());
        File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None).Dispose();
        return path;
    }

    // The sweep of `CreateTempFile` (review 1.2-r1, item 10): every
    // `.tmp-*` of this directory whose last write is more than an hour
    // old goes — a run that was killed left it behind, while a run that
    // is still going wrote its own inside the hour. The clock is
    // `DateTime.UtcNow`, not the injected one: what it is compared
    // against is a filesystem mtime, which lives on the real clock no
    // test provider can move (review 1.2-r2, item N6). This is the one
    // method every download calls, so the sweep runs at the rate of the
    // mirror's own use, and a failure is ignored: a file that cannot go
    // now may go in an hour.
    private void SweepStaleTempFiles()
    {
        try
        {
            foreach (string path in System.IO.Directory.EnumerateFiles(Directory, ".tmp-*"))
            {
                if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1))
                {
                    TryDelete(path);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // The atomic swap (plan ruling "Downloads"). The sidecar goes to its
    // own temp file, then the data file moves first and the sidecar second:
    // a crash between the two renames leaves a sidecar whose hash no longer
    // matches the data file, which `Read` calls unreadable — the pair fails
    // closed, it never passes new data off as old. Any failure removes both
    // temp files and rethrows; the published pair fails closed too: either
    // the previous pair exactly as it was, or — when the sidecar's rename
    // is the failure — new data under the old sidecar, which reads
    // unreadable until the next update.
    public void Commit(MirrorSource source, string tempDataPath, MirrorSidecar sidecar)
    {
        string tempSidecarPath = Path.Combine(Directory, ".tmp-" + Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(tempSidecarPath, sidecar.ToJson());
            File.Move(tempDataPath, DataPath(source), overwrite: true);
            File.Move(tempSidecarPath, SidecarPath(source), overwrite: true);
        }
        catch
        {
            TryDelete(tempDataPath);
            TryDelete(tempSidecarPath);
            throw;
        }
    }

    // The end of a download that will not be committed. Only a `.tmp-`
    // temp file of this store's own directory goes — the temp file
    // `CreateTempFile` handed out, never a published pair and nothing a
    // caller may name elsewhere (review 1.2-r2, item N5) — and both sides
    // of the compare are full paths without the trailing separator, so a
    // Directory given with one still matches (review 1.2-r1, item 10). A
    // file that is already gone or cannot be deleted is not a second
    // failure on top of the first.
    public void Discard(string tempPath)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(tempPath));
        string own = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Directory));
        if (parent is null
            || !string.Equals(Path.TrimEndingDirectorySeparator(parent), own, StringComparison.Ordinal))
        {
            return;
        }

        if (!Path.GetFileName(tempPath).StartsWith(".tmp-", StringComparison.Ordinal))
        {
            return;
        }

        TryDelete(tempPath);
    }

    // The read side (R-022): missing while either file is not there,
    // unreadable when the pair does not vouch for its data, present only
    // when the sidecar's url, size and hash all match the data file. I/O on
    // the two files never throws: an unreadable file is the same verdict as
    // a wrong one, and the caller names the source and its age. A
    // directory the store distrusts makes every pair in it unreadable
    // before a file is even opened: the anchor is gone — and a directory
    // that cannot be judged at all, removed or replaced under the read,
    // is the same unreadable, never an exception past `Read` (review
    // 1.2-r2, item N6).
    public MirrorRead Read(MirrorSource source) => ReadChecked(source).Verdict;

    // The bound read of one source's document (review 1.2-r2, item N2):
    // the data bytes are read once, judged by the sidecar exactly as
    // `Read` judges them, and those same bytes are the document handed
    // back — there is no second read a concurrent update could swap bytes
    // into between the check and the parse. The document comes only with
    // a `Present` verdict and the caller disposes it; bytes that check
    // but do not parse, or parse to another document's shape, are
    // unreadable — the store vouches for data, and the data must be its
    // source's own document.
    public MirrorDocument ReadDocument(MirrorSource source)
    {
        (MirrorRead verdict, byte[]? data) = ReadChecked(source);
        if (data is null)
        {
            return new MirrorDocument(verdict, document: null);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = MirrorSources.MaxJsonDepth });
        }
        catch (JsonException)
        {
            return new MirrorDocument(new MirrorRead.Unreadable("not valid JSON"), document: null);
        }

        string? shapeFailure = MirrorSource.ShapeFailure(source, document.RootElement);
        if (shapeFailure is not null)
        {
            document.Dispose();
            return new MirrorDocument(new MirrorRead.Unreadable(shapeFailure), document: null);
        }

        return new MirrorDocument(verdict, document);
    }

    // The checked pair both reads rest on: `Read`'s answer, and with it —
    // only with `Present` — the data bytes that answer was passed on. The
    // data file is read exactly once (review 1.2-r2, item N2), and the
    // url, the size and the SHA-256 the sidecar is judged against are
    // those of that one read. The whole judgement, the directory's own
    // check included, runs inside the guarded block (review 1.2-r2,
    // item N6): a directory that vanishes mid-check is an unreadable
    // pair, not an exception.
    private (MirrorRead Verdict, byte[]? Data) ReadChecked(MirrorSource source)
    {
        try
        {
            string? distrust = System.IO.Directory.Exists(Directory) ? DirectoryDistrust() : null;
            if (distrust is not null)
            {
                return (new MirrorRead.Unreadable(distrust), null);
            }

            string dataPath = DataPath(source);
            string sidecarPath = SidecarPath(source);
            if (!File.Exists(dataPath) || !File.Exists(sidecarPath))
            {
                return (new MirrorRead.Missing(), null);
            }

            return ReadPair(source, dataPath, sidecarPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (new MirrorRead.Unreadable($"the mirror files could not be read: {ex.Message}"), null);
        }
    }

    // The sidecar and the data bytes it must vouch for, both read once:
    // what was checked is exactly what `ReadDocument` parses.
    private static (MirrorRead Verdict, byte[]? Data) ReadPair(MirrorSource source, string dataPath, string sidecarPath)
    {
        MirrorSidecar? sidecar = MirrorSidecar.Parse(File.ReadAllBytes(sidecarPath));
        if (sidecar is null)
        {
            return (new MirrorRead.Unreadable("the sidecar is not valid JSON or a field is missing"), null);
        }

        if (sidecar.Url != source.Uri)
        {
            return (new MirrorRead.Unreadable($"the sidecar names the url {sidecar.Url}, the source is {source.Uri}"), null);
        }

        byte[] data = File.ReadAllBytes(dataPath);
        if (data.Length != sidecar.Size)
        {
            return (new MirrorRead.Unreadable(string.Create(
                CultureInfo.InvariantCulture, $"the data file is {data.Length} bytes, the sidecar says {sidecar.Size}")), null);
        }

        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(data)), sidecar.Sha256, StringComparison.Ordinal))
        {
            return (new MirrorRead.Unreadable("the SHA-256 of the data file differs from the sidecar"), null);
        }

        return (new MirrorRead.Present(sidecar), data);
    }

    // Why the store judges its own directory (review 1.2-r1, item 4): the
    // sidecar's hash lives in the same directory as the data it vouches
    // for, so the directory is the trust anchor — whoever can write it can
    // plant a matching pair, and `Read` would call it present and fresh.
    // Whoever owns it can do the same without a write bit: a shared
    // `XDG_CACHE_HOME` lets another account create a 0755 sy11a-deps it
    // owns and fill it with a pair the store would read as present (#824),
    // so on Unix a directory another uid owns is named here too, through
    // the libc stat read of `MirrorOwner` — and so is a directory the
    // owner read cannot judge at all, which fails closed. Windows names
    // no portable owner an API could compare, so it takes the weaker
    // stance (#824): a mirror outside the user's profile is refused
    // instead of trusted. The parents are still unchecked: the residual
    // is that the root the mirror lives under is the operator's to keep
    // private (review 1.2-r2, item N1). Null when the directory may be
    // trusted. The owner read runs last, after the cheap managed
    // judgements, so a directory they refuse never pays the native read
    // and the common clean directory pays one small stat; the OS check
    // keeps the platform-specific calls inside their platform (CA1416).
    public string? DirectoryDistrust()
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsDistrust();
        }

        if (new DirectoryInfo(Directory).LinkTarget is not null)
        {
            return $"the mirror directory {Directory} is a link";
        }

        if ((File.GetUnixFileMode(Directory) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite))
            is not UnixFileMode.None)
        {
            return $"the mirror directory {Directory} is writable by group or others";
        }

        return OwnerDistrust();
    }

    // The Windows half of the judgement (#824): Windows judges the
    // directory by where it sits, not by who owns it. A mirror inside the
    // user's profile is the user's own by construction — the default
    // `~/.cache` path resolves there — and a mirror outside it (a
    // non-home `XDG_CACHE_HOME`) is refused, the weaker stance Windows
    // has without a portable owner check. The paths compare whole,
    // rooted, and case-insensitively, the way Windows itself spells
    // them; a profile that cannot be named refuses, fail closed.
    private string? WindowsDistrust()
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Directory));
        string profile = Path.TrimEndingDirectorySeparator(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (profile.Length is 0)
        {
            return $"the mirror directory {path} could not be judged: Windows named no user profile";
        }

        if (string.Equals(path, profile, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"the mirror directory {path} is outside the user profile {profile}";
    }

    // The Unix owner half of the judgement (#824): the directory's owner
    // uid against the process's own, through the one libc read of
    // `MirrorOwner`. A mismatch is the refusal — the owner can replace or
    // plant a pair no write bit this store's other checks would see —
    // and so is an owner read that cannot answer: the store fails
    // closed, it never trusts a directory it could not judge.
    private string? OwnerDistrust()
    {
        (uint owner, uint process)? read = MirrorOwner.TryOwner(Directory);
        if (read is null)
        {
            return $"the mirror directory {Directory} could not be judged: the owner read failed";
        }

        (uint owner, uint process) = read.Value;
        if (owner == process)
        {
            return null;
        }

        string ownerText = owner.ToString(CultureInfo.InvariantCulture);
        string processText = process.ToString(CultureInfo.InvariantCulture);
        return $"the mirror directory {Directory} is owned by uid {ownerText}, not by this user (uid {processText})";
    }

    // The store's directory, created on first use. On Unix it is the
    // user's alone — read, write and search for the user, nothing for group
    // and others: another account on the host has no business reading or
    // planting advisories. An existing directory is used as it is,
    // whatever its mode or target, so it is judged here too, new or old
    // alike, and on Windows the judgement runs as well (m6, #824): a
    // download into a directory outside the user profile refuses here with
    // the same reason a read gives it, so the store can never write a
    // mirror its own reads would distrust. A distrusted directory is
    // `IOException`, the store's own failure, which the downloader reports
    // per source. The guard is inverted, so the throw ends the method
    // (RCS1208).
    private void EnsureDirectory()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            if (OperatingSystem.IsWindows())
            {
                _ = System.IO.Directory.CreateDirectory(Directory);
            }
            else
            {
                _ = System.IO.Directory.CreateDirectory(
                    Directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        string? distrust = DirectoryDistrust();
        if (distrust is null)
        {
            return;
        }

        throw new IOException(distrust);
    }

    // A delete that a cleanup may call on a file that is gone or locked:
    // the outcome of the delete is not worth a new failure.
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
