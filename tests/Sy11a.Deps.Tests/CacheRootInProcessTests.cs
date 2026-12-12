using System.Runtime.Versioning;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The run under a home that is not an absolute path (#1094, the #972 review's minor 1): the default mirror's cache root cannot
/// be computed, and <c>DepsCommandLine.RunAsync</c> (the overload without a mirror, which the program uses) answers the
/// tool's own failure shape - the <c>sy11a-deps:</c> stderr line and exit 2, the code of every other mirror failure - and never
/// an exception out of the run. Reverting the catch lets <see cref="Sy11a.Gate.ToolCacheRootException"/> escape and the row
/// errors. The mirror seam of the other rows hands its own <c>MirrorOptions</c> and never reaches this path, so this row uses
/// the program's entry. <c>HOME</c> and <c>XDG_CACHE_HOME</c> are process wide and are put back. Unix only.
/// </summary>
[Collection(InProcessGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class CacheRootInProcessTests : IDisposable
{
    private static readonly FixedTimeProvider _clock = new(new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero));

    private readonly string? _home = Environment.GetEnvironmentVariable("HOME");

    private readonly string? _xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

    private readonly string _work = Directory.CreateTempSubdirectory("sy11a-deps-cacheroot-").FullName;

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("HOME", _home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _xdg);
        Directory.Delete(_work, recursive: true);
    }

    [Theory]
    [InlineData("relative/home")]
    [InlineData(".")]
    public async Task A_HOME_that_is_not_an_absolute_path_exits_2_with_the_stderr_line_naming_the_computed_homeAsync(string home)
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
        Environment.SetEnvironmentVariable("HOME", home);

        // The home .NET computes for that HOME: the empty string when the HOME names no existing directory (the relative
        // one), the value itself when it does (the current directory). The guard refuses the COMPUTED home, so the row
        // names that one - the raw variable is not what the guard sees.
        string computed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        DepsRun run = await InProcessDeps.RunAsync(_work, _clock, TestContext.Current.CancellationToken, "check", "--full");

        Assert.Equal(2, run.ExitCode);
        Assert.StartsWith("sy11a-deps: ", run.Error, StringComparison.Ordinal);
        Assert.False(Path.IsPathRooted(computed), "the premise of the row: the computed home is not an absolute path");
        Assert.Contains("'" + computed + "'", run.Error, StringComparison.Ordinal);
        Assert.Contains("not an absolute path", run.Error, StringComparison.Ordinal);
        Assert.Equal(string.Empty, run.Output);
        Assert.False(Directory.Exists(Path.Combine(_work, ".cache")), "the run created a mirror under the relative home");
    }
}
