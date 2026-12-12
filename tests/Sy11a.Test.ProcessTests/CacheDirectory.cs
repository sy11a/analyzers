namespace Sy11a.Test.ProcessTests;

// A temp directory under the user's cache folder ($XDG_CACHE_HOME, else ~/.cache), not under /tmp: /tmp is a tmpfs
// on the operator's machines, and the design-time builds write intermediate build output here.
internal sealed class CacheDirectory : IDisposable
{
    public CacheDirectory()
    {
        string cacheRoot = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } xdg && System.IO.Path.IsPathRooted(xdg)
            ? xdg
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        Path = System.IO.Path.Combine(cacheRoot, "sy11a-test-tests", Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
