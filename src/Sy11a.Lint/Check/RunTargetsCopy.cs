using System.Security.Cryptography;

namespace Sy11a.Lint.Check;

// The per-run copy of sy11a-lint.targets (and sy11a.inject.targets when
// present) the child builds import. The copy lives under <tempRoot>/tool
// (created by Create) and is marked read-only (a guard against accidental
// writes only: the owner of the files can still change them, so the hash
// check is what detects a change). Create records the SHA-256 (lower-case
// hex) of every copy it writes; Verify re-hashes them after the dispatch
// and returns null when every recorded copy is still present and
// unchanged, or a SY-TRUST-shaped message when one changed during the
// build or went missing. A change that stays is SY-TRUST; this catches a
// change that stays, not one restored before the compare.
internal sealed class RunTargetsCopy
{
    private const string TargetsFileName = "sy11a-lint.targets";
    private const string InjectTargetsFileName = "sy11a.inject.targets";

    private readonly Dictionary<string, string> _pathToHash;

    private RunTargetsCopy(string targetsPath, Dictionary<string, string> pathToHash)
    {
        TargetsPath = targetsPath;
        _pathToHash = pathToHash;
    }

    public string TargetsPath { get; }

    public static RunTargetsCopy Create(string sourceDirectory, string tempRoot)
    {
        string runToolDirectory = Path.Combine(tempRoot, "tool");
        _ = Directory.CreateDirectory(runToolDirectory);

        Dictionary<string, string> pathToHash = [with(StringComparer.Ordinal)];
        string targetsPath = Path.Combine(runToolDirectory, TargetsFileName);
        string sourceTargetsPath = Path.Combine(sourceDirectory, TargetsFileName);
        File.Copy(sourceTargetsPath, targetsPath);
        pathToHash[targetsPath] = HashFile(targetsPath);
        MarkReadOnly(targetsPath);

        string sourceInjectTargetsPath = Path.Combine(sourceDirectory, InjectTargetsFileName);
        if (File.Exists(sourceInjectTargetsPath))
        {
            string injectTargetsPath = Path.Combine(runToolDirectory, InjectTargetsFileName);
            File.Copy(sourceInjectTargetsPath, injectTargetsPath);
            pathToHash[injectTargetsPath] = HashFile(injectTargetsPath);
            MarkReadOnly(injectTargetsPath);
        }

        return new RunTargetsCopy(targetsPath, pathToHash);
    }

    public string? Verify()
    {
        foreach (KeyValuePair<string, string> entry in _pathToHash)
        {
            string copyPath = entry.Key;
            string expectedHash = entry.Value;
            string? currentHash = HashFileOrNull(copyPath);
            if (currentHash is null)
            {
                return $"the per-run copy of {Path.GetFileName(copyPath)} at {copyPath} is missing after the build";
            }
            if (!string.Equals(currentHash, expectedHash, StringComparison.Ordinal))
            {
                return $"the per-run copy of {Path.GetFileName(copyPath)} at {copyPath} changed during the build";
            }
        }
        return null;
    }

    private static string HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string? HashFileOrNull(string path)
    {
        try
        {
            return HashFile(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static void MarkReadOnly(string path) => File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

    // Resets attributes under <tempRoot> on every OS: a read-only copy
    // blocks the delete on Windows. .NET's ReadOnly on Unix clears every
    // write bit, so the same reset also lets the cleanup succeed when a
    // tool copy was touched (the same way Windows needs the attribute
    // cleared).
    //
    // The reset walks the WHOLE run root (#962, the Opus final round):
    // the sandboxed restore and build write more than the tool copies -
    // the throwaway trees under <tempRoot>/restore-home, the build
    // attempt directories - and a directory they left without the user
    // write bit (0555 refuses its own contents' deletion: removing an
    // entry needs write permission on the PARENT) leaked the whole root
    // in TMPDIR when the delete then failed. The no-throw contract stays
    // - this runs from the run's finally, and a cleanup failure must
    // never mask the run's own result - but the failure is no longer
    // silent: it is named on stderr, where the operator can act on the
    // leaked root. The reset itself is best effort per entry, guarded
    // like every attribute write in the gate: an entry that cannot be
    // reset is skipped, and the delete attempt below is what reports the
    // outcome.
    internal static void DeleteRunRoot(string tempRoot)
    {
        if (Directory.Exists(tempRoot))
        {
            ResetTreeForDelete(tempRoot);
        }

        try
        {
            Directory.Delete(tempRoot, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"sy11a-lint: could not delete the run root {tempRoot}: {e.Message}");
        }
    }

    // The guarded reset of one run root's tree: directories get the user
    // read/write/execute bits back (write so their entries can be
    // deleted, read and execute so this walk can descend into them), and
    // files drop every attribute (the read-only marks of the tool copies
    // and the Unix write bits with them). Links are left alone - chmod
    // and the attribute reset follow a link, and the run's cleanup must
    // never change the mode of something outside the run root (the delete
    // itself never follows one: unlink removes the link, not its target).
    private static void ResetTreeForDelete(string directory)
    {
        if (IsLink(directory))
        {
            return;
        }

        TryGrantUserAccess(directory);
        List<string> subdirectories = [];
        try
        {
            subdirectories.AddRange(Directory.EnumerateDirectories(directory));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        foreach (string subdirectory in subdirectories)
        {
            ResetTreeForDelete(subdirectory);
        }

        List<string> files = [];
        try
        {
            files.AddRange(Directory.EnumerateFiles(directory));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        foreach (string file in files)
        {
            if (!IsLink(file))
            {
                TryResetAttributes(file);
            }
        }
    }

    // chmod u+rwx on one directory, guarded, Unix only: the Windows
    // delete needs no mode (FileAttributes.ReadOnly never applies to a
    // directory), and the OS check is the shape that satisfies CA1416
    // cross-platform (the same guard InjectPackages and
    // BannedSymbolsCopyCheck use).
    private static void TryGrantUserAccess(string directory)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(
                directory,
                File.GetUnixFileMode(directory) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    // The file half of the reset (the shape this class already used for
    // the tool copies, now for every file under the run root): Normal
    // drops ReadOnly on Windows and restores the Unix write bits.
    private static void TryResetAttributes(string file)
    {
        try
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    // A link is never followed into a mode change (see
    // ResetTreeForDelete); FileInfo answers for directory paths too.
    private static bool IsLink(string path)
    {
        try
        {
            FileSystemInfo info = new FileInfo(path);
            return info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return true;
        }
    }
}