using Sy11a.Gate.FileTree;

namespace Sy11a.Gate;

// The copy of a sandboxed step's output back to the host (#1369 S4-2b,
// F4). A sandboxed step (sy11a-test's graph read and build) writes into a
// folder of its own run directory (ToolSandboxPlan.CreateRunDirectory),
// never into the host's temp root, which no sandbox binds; once the step
// has exited (its PID namespace and --die-with-parent leave nothing of it
// running) the host copies the folder's top-level regular files into its
// own directory and reads them there. The host directory is reset first,
// so no file of an earlier step survives. The step's code wrote the
// folder, so nothing in it is followed: the folder and every entry are
// judged by lstat, and a link, a subdirectory, a FIFO, a socket or a
// device is a refusal, never a copy - a link would let the step's code
// point the host's read at a file it cannot write itself, and a FIFO
// would hang the read. A folder the step did not write is no refusal:
// nothing is copied, and the reader of the host directory meets an empty
// one (its own failure). The caller words the refusal under its own id.
//
// The copy itself is race-free on Linux (#1369 S4-2b review minor 1): each
// entry is read through TreeFileRead, anchored at the run directory that
// holds the folder - the folder opened with O_NOFOLLOW, the entry checked
// by fstatat without following it, opened with O_NOFOLLOW, O_NONBLOCK and
// O_CLOEXEC, its descriptor's fstat compared with the check (the same
// device and inode, still a regular file with one name), the bytes read
// from that descriptor - and written to a host file created new (O_EXCL:
// no overwrite, and a link at the name is never followed). An entry
// swapped for a link or a FIFO after the check is refused, never copied.
// A refusal leaves the host directory empty. Off Linux the BCL copy stands.
public static class ToolRunOutput
{
    // The bound of one copied file: a graph fact or a build record past it
    // is refused, never read into memory.
    private const long MaxFileBytes = 512L * 1024 * 1024;

    // Copies `source`'s top-level regular files into `hostDirectory`
    // after resetting it: null on success, else the refusal, which names
    // `step` (for example "the graph read").
    public static string? CopyBack(string source, string hostDirectory, string step)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        try
        {
            if (Directory.Exists(hostDirectory))
            {
                Directory.Delete(hostDirectory, recursive: true);
            }

            _ = Directory.CreateDirectory(hostDirectory);
            if (KindRefusal(source, step, allowDirectory: true) is { } folderRefusal)
            {
                return folderRefusal;
            }

            if (!Directory.Exists(source))
            {
                return null;
            }

            if (CopyFiles(source, hostDirectory, step) is not { } copyRefusal)
            {
                return null;
            }

            Directory.Delete(hostDirectory, recursive: true);
            _ = Directory.CreateDirectory(hostDirectory);
            return copyRefusal;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"the output of {step} cannot be copied back from {ShownText.Neutralise(source)} to {ShownText.Neutralise(hostDirectory)}: {ex.Message} (decision 0009, #1369)";
        }
    }

    private static string? CopyFiles(string source, string hostDirectory, string step)
    {
        List<string> entries = [.. Directory.EnumerateFileSystemEntries(source)];
        foreach (string entry in entries)
        {
            if (KindRefusal(entry, step, allowDirectory: false) is { } entryRefusal)
            {
                return entryRefusal;
            }
        }

        bool linkSafe = UnixStat.HostLimitation("the copy of a sandboxed step's output") is null;
        foreach (string entry in entries)
        {
            string destination = Path.Combine(hostDirectory, Path.GetFileName(entry));
            if (!linkSafe)
            {
                File.Copy(entry, destination, overwrite: false);
            }
            else if (CopyLinkSafe(entry, source, destination, step) is { } readRefusal)
            {
                return readRefusal;
            }
        }

        return null;
    }

    // One entry through the link-safe read (the class comment), anchored
    // at the run directory that holds `source`, so `source` itself is
    // opened with O_NOFOLLOW too; the bytes go to `destination`, created
    // new. Null when it was copied, else the refusal.
    private static string? CopyLinkSafe(string entry, string source, string destination, string step)
    {
        string anchor = Path.GetDirectoryName(Path.GetFullPath(source)) ?? source;
        TreeFileReadResult read = TreeFileRead.ReadRegular(entry, anchor, MaxFileBytes);
        if (read.Kind is not TreeFileReadKind.Read)
        {
            return $"{step} left {ShownText.Neutralise(entry)} in its output, which the host does not copy back: {read.RefusalReason(MaxFileBytes)} (decision 0009, #1369)";
        }

        using FileStream stream = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(read.Bytes.Span);
        return null;
    }

    // The refusal of a path whose own kind (lstat, never followed) is not
    // a regular file - or, with `allowDirectory`, a directory - and null
    // for a path of the right kind and for a missing one. Off Linux the
    // BCL's view stands in: a link (a reparse point or a link target) and,
    // for an entry, a directory are refused.
    private static string? KindRefusal(string path, string step, bool allowDirectory)
    {
        string? kind = UnixStat.HostLimitation("the copy of a sandboxed step's output") is null
            ? LinuxKind(path, allowDirectory)
            : PortableKind(path, allowDirectory);
        return kind is null
            ? null
            : $"{step} wrote a link or a folder into its output: {ShownText.Neutralise(path)} is {kind}; the host copies back regular files only (decision 0009, #1369)";
    }

    private static string? LinuxKind(string path, bool allowDirectory)
    {
        if (UnixStat.TryLStat(path) is not { } facts)
        {
            return File.Exists(path) || Directory.Exists(path) ? "unreadable" : null;
        }

        bool accepted = allowDirectory ? UnixStat.IsDirectory(facts.Mode) : UnixStat.IsRegular(facts.Mode);
        if (accepted)
        {
            return null;
        }

        return UnixStat.IsRegular(facts.Mode) ? "a regular file" : UnixStat.KindWord(facts.Mode);
    }

    internal static string? PortableKind(string path, bool allowDirectory)
    {
        bool isDirectory = Directory.Exists(path);
        FileSystemInfo info = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists)
        {
            return null;
        }

        if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return "a symbolic link";
        }

        if (isDirectory == allowDirectory)
        {
            return null;
        }

        return isDirectory ? "a directory" : "a regular file";
    }
}
