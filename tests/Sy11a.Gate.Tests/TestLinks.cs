namespace Sy11a.Gate.Tests;

/// <summary>
/// Symbolic links on the real file system for the tests of the tree walk and of the link hardening; a platform that cannot create them skips the test.
/// </summary>
internal static class TestLinks
{
    /// <summary>
    /// Creates the link at <paramref name="path"/> (and its parent directory) pointing at <paramref name="target"/>.
    /// </summary>
    public static void Create(string path, string target, bool toDirectory)
    {
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (toDirectory)
            {
                _ = Directory.CreateSymbolicLink(path, target);
            }
            else
            {
                _ = File.CreateSymbolicLink(path, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("symbolic links cannot be created here: " + ex.Message);
        }
    }

    /// <summary>
    /// Creates a link to a directory at <paramref name="path"/>.
    /// </summary>
    public static void Dir(string path, string target) => Create(path, target, toDirectory: true);

    /// <summary>
    /// Creates a link to a file at <paramref name="path"/>.
    /// </summary>
    public static void FileLink(string path, string target) => Create(path, target, toDirectory: false);

    /// <summary>
    /// Replaces the file at <paramref name="path"/> with a link to <paramref name="target"/> (a typechange in the working tree).
    /// </summary>
    public static void ReplaceFileWithLink(string path, string target)
    {
        File.Delete(path);
        Create(path, target, toDirectory: false);
    }

    /// <summary>
    /// Replaces the directory at <paramref name="path"/> with a link to the directory <paramref name="target"/>.
    /// </summary>
    public static void ReplaceDirectoryWithLink(string path, string target)
    {
        Directory.Delete(path, recursive: true);
        Create(path, target, toDirectory: true);
    }

    /// <summary>
    /// Takes every permission from the file; false when that cannot make it unreadable here (Windows, a privileged user, a file system without modes).
    /// </summary>
    public static bool MakeUnreadable(string path)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return false;
        }

        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            _ = File.ReadAllBytes(path);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }
}
