using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The tool cache root is an absolute path or nothing (#1094, the #972 review's minor 1): with no rooted
/// <c>XDG_CACHE_HOME</c>, a <c>HOME</c> that is not an absolute path would make the cache root - the parent of every pinned
/// tool the installers start - a path relative to the current directory. <see cref="ToolDownload.CacheRoot"/> refuses it with
/// <see cref="ToolCacheRootException"/>, naming the home. A blank <c>HOME</c> is not a row: .NET answers the passwd entry for
/// an empty one on Unix, so the blank branch of the guard cannot be reached through the variable; the whitespace row below is
/// the closest input. <c>HOME</c> and <c>XDG_CACHE_HOME</c> are process wide and are put back. Unix only (the variable is
/// <c>HOME</c>).
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolCacheRootTests : IDisposable
{
    private readonly ProcessStateScope _state = new("HOME", "XDG_CACHE_HOME");

    private readonly string _scratch = Directory.CreateTempSubdirectory("sy11a-cache-root-").FullName;

    public void Dispose()
    {
        _state.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    // The home .NET computes for a HOME: the empty string when the HOME names no existing directory (the relative ones
    // below), the value itself when it does (the current directory). The guard refuses the COMPUTED home, so the rows name
    // that one - the raw variable is not what the guard sees.
    private static string ComputedHome()
        => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // Reverting the guard in CacheRoot (the string.IsNullOrWhiteSpace / IsPathRooted refusal) answers
    // Path.Combine(home, ".cache") - a relative path - and these rows fail for want of the exception.
    [Theory]
    [InlineData("relative/home")]
    [InlineData(".")]
    [InlineData("home")]
    [InlineData(" ")]
    public void A_HOME_that_is_not_an_absolute_path_is_refused_naming_the_computed_home(string home)
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
        Environment.SetEnvironmentVariable("HOME", home);

        string computed = ComputedHome();

        ToolCacheRootException exception = Assert.Throws<ToolCacheRootException>(() => ToolDownload.CacheRoot());

        Assert.False(Path.IsPathRooted(computed), "the premise of the row: the computed home is not an absolute path");
        Assert.Contains("'" + computed + "'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not an absolute path", exception.Message, StringComparison.Ordinal);
        Assert.Contains("XDG_CACHE_HOME", exception.Message, StringComparison.Ordinal);
    }

    // A relative XDG_CACHE_HOME is not "set and absolute": the lookup falls through to HOME, which is then refused.
    [Fact]
    public void A_relative_XDG_CACHE_HOME_does_not_rescue_a_relative_HOME()
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", "relative/cache");
        Environment.SetEnvironmentVariable("HOME", "relative/home");

        _ = Assert.Throws<ToolCacheRootException>(() => ToolDownload.CacheRoot());
    }

    // The control: a rooted HOME answers <home>/.cache, so the refusals above are the guard and not a CacheRoot that always
    // throws. The HOME is an existing directory: .NET answers the empty string for a HOME that names none.
    [Fact]
    public void A_rooted_HOME_answers_the_cache_root_under_it()
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
        Environment.SetEnvironmentVariable("HOME", _scratch);

        string root = ToolDownload.CacheRoot();

        Assert.Equal(Path.Combine(_scratch, ".cache"), root);
        Assert.True(Path.IsPathRooted(root));
    }

    // The other control: a rooted XDG_CACHE_HOME wins and a relative HOME is never consulted.
    [Fact]
    public void A_rooted_XDG_CACHE_HOME_wins_over_a_relative_HOME()
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", "/tmp/sy11a-xdg-control");
        Environment.SetEnvironmentVariable("HOME", "relative/home");

        Assert.Equal("/tmp/sy11a-xdg-control", ToolDownload.CacheRoot());
    }
}
