namespace Sy11a.Lint.Tests;

/// <summary>
/// The directory every e2e fixture is created under: <c>~/.cache/sy11a-lint-e2e</c>, never the system temp directory. The
/// lint (and the SDK) walk up from each project to the nearest <c>global.json</c> / <c>Directory.Build.props</c>, so a
/// stray file in <c>/tmp</c> would otherwise be found by every fixture (#1108). Each fixture still deletes its own
/// GUID-named directory on dispose.
/// </summary>
public static class E2eRoot
{
    public static string Path { get; } = Create();

    private static string Create()
    {
        string? cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(cache) || !System.IO.Path.IsPathRooted(cache))
        {
            cache = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        }

        string root = System.IO.Path.Combine(cache, "sy11a-lint-e2e");
        _ = Directory.CreateDirectory(root);
        return root;
    }
}
