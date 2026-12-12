using System.Text;
using Sy11a.Gate.FileTree;

namespace Sy11a.Arch.Cli;

// #1419: one read of a manifest before the sandboxed load, and what the gate
// later judges from it, never reading the file again. The read is the gate's
// link-safe one (TreeFileRead, as the debt command reads its manifest): a
// regular file with one name, within MaxBytes, below `root`; a link, a FIFO,
// a device, a second hard link or a file past the bound is never opened or
// followed. Text is the read bytes decoded as File.ReadAllText decodes them
// (a byte order mark chooses the encoding, else UTF-8), so a manifest parses
// as it did before. Problem is the SY-MANIFEST text of a read that did not
// answer bytes: the missing manifest keeps its old words, anything else is
// "could not read". Fingerprint is the repository pin's fingerprint of the
// file (PinnedFileFingerprint): for a read file, of the same bytes Text was
// decoded from, so the hash and the judged text are one read.
//
// Off Linux (ruling Q1, no descriptor read) the file is read by its path with
// the refusals the host can check: a link and a file past the bound.
internal sealed record PinnedManifest(string? Text, string? Problem, string Fingerprint)
{
    // The bound of the read, the debt command's manifest bound.
    internal const long MaxBytes = 16L * 1024 * 1024;

    public static PinnedManifest Read(string manifestPath, string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        TreeFileReadResult read = TreeFileRead.ReadRegular(manifestPath, root, MaxBytes);
        return read.Kind switch
        {
            TreeFileReadKind.Read => FromBytes(read.Bytes),
            TreeFileReadKind.Gone => Missing(manifestPath),
            TreeFileReadKind.Unsupported when !OperatingSystem.IsLinux() => ReadByPath(manifestPath),
            _ => Refused(manifestPath, read.RefusalReason(MaxBytes)),
        };
    }

    // The manifest parsed from the text read before the load; a read that
    // answered no bytes throws ManifestMissingException with its Problem, an
    // invalid manifest ManifestInvalidException, as ManifestReader.ReadFile.
    public ManifestLoad Parse(string manifestPath)
    {
        if (Text is null)
        {
            throw new ManifestMissingException(Problem ?? $"could not read architecture.yaml at {manifestPath}");
        }

        return ManifestReader.Parse(manifestPath, Text);
    }

    private static PinnedManifest FromBytes(ReadOnlyMemory<byte> bytes)
    {
        using MemoryStream stream = new(bytes.ToArray(), writable: false);
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return new PinnedManifest(reader.ReadToEnd(), Problem: null, PinnedFileFingerprint.OfRegularBytes(bytes.Span));
    }

    private static PinnedManifest ReadByPath(string manifestPath)
    {
        try
        {
            FileInfo info = new(manifestPath);
            if (info.LinkTarget is not null)
            {
                return Refused(manifestPath, "it is a symbolic link, and the read does not follow it");
            }

            if (!info.Exists)
            {
                return Missing(manifestPath);
            }

            return info.Length > MaxBytes
                ? Refused(manifestPath, "it is past the bound of the read")
                : FromBytes(File.ReadAllBytes(manifestPath));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Missing(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refused(manifestPath, ex.Message);
        }
    }

    // The missing manifest in ManifestReader.ReadText's words: its
    // directory's own absence keeps its own wording.
    private static PinnedManifest Missing(string manifestPath)
    {
        string problem = Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(manifestPath)))
            ? $"architecture.yaml not found at {manifestPath}; every repository needs one"
            : $"the directory of architecture.yaml does not exist: {manifestPath}";
        return new PinnedManifest(Text: null, problem, PinnedFileFingerprint.Of(manifestPath));
    }

    private static PinnedManifest Refused(string manifestPath, string reason)
        => new(Text: null, $"could not read architecture.yaml at {manifestPath}: {reason}", PinnedFileFingerprint.Of(manifestPath));
}
