namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// The directory handling of the packed-tool fixture (#1051): the best-effort removal the fixture always used, and the
/// reset between two pack attempts.
/// </summary>
internal static class PackDirectories
{
    /// <summary>
    /// Deletes <paramref name="root"/> with its contents; a missing directory, or one that cannot be deleted, is no error.
    /// </summary>
    internal static void Remove(string root)
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Removes every directory of <paramref name="remove"/>, then creates every directory of <paramref name="recreate"/>
    /// empty.
    /// </summary>
    internal static void Reset(IEnumerable<string> remove, IEnumerable<string> recreate)
    {
        foreach (string directory in remove)
        {
            Remove(directory);
        }

        foreach (string directory in recreate)
        {
            _ = Directory.CreateDirectory(directory);
        }
    }
}
