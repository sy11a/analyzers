namespace Sy11a.Arch.Tests;

/// <summary>
/// A directory under the temp path, outside any git repository; removed on dispose.
/// </summary>
internal sealed class TempDirectory : IDisposable
{
    private readonly string _root;

    /// <summary>
    /// Creates the directory; with <paramref name="parent"/> it lies under a fresh parent directory of that name (e.g. <c>bin</c>).
    /// </summary>
    public TempDirectory(string? parent = null)
        : this(System.IO.Path.GetTempPath(), parent)
    {
    }

    private TempDirectory(string baseDirectory, string? parent)
    {
        _root = System.IO.Path.Combine(baseDirectory, "sy11a-arch-test-" + Guid.NewGuid().ToString("N"));
        Path = parent is null ? _root : System.IO.Path.Combine(_root, parent, "repo");
        _ = Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>
    /// A directory under the system temp directory <c>/tmp</c>, whatever TMPDIR says: the TMPDIR a row hands a run beside a
    /// test-owned <c>HOME</c> must lie at or under /tmp or that <c>HOME</c> (#1422), and a folder under the <c>HOME</c> would
    /// show in the rows that compare the home's tree.
    /// </summary>
    public static TempDirectory UnderSystemTemp() => new("/tmp", parent: null);

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string WriteFile(string name, string content)
    {
        string full = Combine(name);
        _ = Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
